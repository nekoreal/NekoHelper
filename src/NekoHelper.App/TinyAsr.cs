using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace NekoHelper.App;

// TinyASR C API v10. VoiceInput serializes access, including session reset and disposal.
internal sealed class TinyAsr : IDisposable
{
    private const string Library = "tinyasr.dll";
    private const string Speech = "en-ru-uk.tzf";
    private const string Vad = "silero_vad.onnx";
    private readonly byte[] error = new byte[512];
    private readonly bool lowCpu;
    private readonly string? wakeContext;
    private readonly StringBuilder committed = new();
    private float[] samples = new float[1600];
    private const int IdleLimit = 60 * 16000;
    private readonly float[] overlap = new float[16000];
    private int idleSamples;
    private int overlapCount;
    private nint model;
    private nint session;

    public static string? FindModel()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "models", "tinyasr");
        return Environment.Is64BitProcess && File.Exists(Path.Combine(AppContext.BaseDirectory, Library))
            && File.Exists(Path.Combine(directory, Speech)) && File.Exists(Path.Combine(directory, Vad))
            ? directory : null;
    }

    public TinyAsr(string directory, bool lowCpu, string[]? wakePhrases)
    {
        this.lowCpu = lowCpu;
        // Separate names so that the context extractor cannot pair adjacent entries.
        if (wakePhrases is { Length: > 0 })
            wakeContext = string.Join(" . ", wakePhrases);
        if (tinyasr_version() != 10)
            throw new InvalidOperationException("Нужна библиотека TinyASR с API версии 10.");
        model = tinyasr_load_file(Path.Combine(directory, Speech), Path.Combine(directory, Vad), error, (nuint)error.Length);
        if (model == 0)
            throw Failure();
        try
        {
            tinyasr_set_threads(model, 1);
            Reset();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private InvalidOperationException Failure() =>
        new("TinyASR: " + Encoding.UTF8.GetString(error).TrimEnd('\0'));

    public void Reset()
    {
        ObjectDisposedException.ThrowIf(model == 0, this);
        if (session != 0)
            tinyasr_session_free(session);
        session = tinyasr_session_new(model, "ru", 0, 0, lowCpu ? 1 : 0, error, (nuint)error.Length);
        if (session == 0)
            throw Failure();
        if (wakeContext is not null)
            tinyasr_session_set_context(session, wakeContext, 0, 0, 0);
        committed.Clear();
        idleSamples = overlapCount = 0;
    }

    public unsafe (string Text, bool Final)? Push(ReadOnlySpan<byte> pcm)
    {
        ObjectDisposedException.ThrowIf(session == 0, this);
        var input = MemoryMarshal.Cast<byte, short>(pcm);
        // v10 trims its audio history on commits. Recycle a long idle session too,
        // keeping a second of context in case a word began just before the reset.
        int prefix = idleSamples >= IdleLimit ? overlapCount : 0;
        if (input.Length + prefix > samples.Length)
            samples = new float[input.Length + prefix];
        if (prefix > 0)
        {
            Reset();
            overlap.AsSpan(0, prefix).CopyTo(samples);
        }
        for (int i = 0; i < input.Length; i++)
            samples[prefix + i] = input[i] * (1f / 32768);
        nint events;
        fixed (float* data = samples)
            events = tinyasr_session_push(session, data, (nuint)(input.Length + prefix));
        if (events == 0)
            throw new InvalidOperationException("TinyASR не обработала звук.");
        // The returned UTF-8 data belongs to the session until its next call.
        var json = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)events);
        if (json.SequenceEqual("[]"u8))
        {
            idleSamples += input.Length;
            if (idleSamples > IdleLimit - overlap.Length)
            {
                int count = Math.Min(input.Length, overlap.Length - overlapCount);
                samples.AsSpan(prefix + input.Length - count, count).CopyTo(overlap.AsSpan(overlapCount));
                overlapCount += count;
            }
            return null;
        }
        idleSamples = overlapCount = 0;
        using var document = JsonDocument.Parse(json.ToArray());
        StringBuilder? partial = null;
        bool updated = false;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            switch (item.GetProperty("type").GetString())
            {
                case "commit":
                    Append(committed, item.GetProperty("words"));
                    partial = null;
                    updated = true;
                    break;
                case "partial":
                    partial = new StringBuilder();
                    Append(partial, item.GetProperty("open"));
                    Append(partial, item.GetProperty("tail"));
                    updated = true;
                    break;
                // "eou" alone is an early prediction, not a confirmed transcript.
            }
        }
        if (!updated)
            return null;
        if (partial is { Length: > 0 })
            return (committed.Length == 0 ? partial.ToString() : $"{committed} {partial}", false);
        string text = committed.ToString();
        bool final = text.TrimEnd('»', '"', ')').LastOrDefault() is '.' or '!' or '?' or '…';
        if (final)
            committed.Clear();
        return (text, final);
    }

    private static void Append(StringBuilder builder, JsonElement words)
    {
        foreach (var word in words.EnumerateArray())
        {
            if (builder.Length > 0 && !(word.TryGetProperty("join", out var join) && join.GetBoolean()))
                builder.Append(' ');
            builder.Append(word.GetProperty("text").GetString());
        }
    }

    // Called on the same audio thread as Push, only for a missed short reply.
    // The full-context decoder shares the loaded model and never writes an audio file.
    internal unsafe string ReadClip(ReadOnlySpan<float> pcm)
    {
        ObjectDisposedException.ThrowIf(model == 0, this);
        nint file = tinyasr_file_new(model, "ru", 0, error, (nuint)error.Length);
        if (file == 0)
            return "";
        try
        {
            fixed (float* data = pcm)
                tinyasr_file_push(file, data, (nuint)pcm.Length);
            tinyasr_file_finish(file);
            var result = new StringBuilder();
            for (nint words = tinyasr_file_next(file); words != 0; words = tinyasr_file_next(file))
            {
                var json = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)words);
                using var document = JsonDocument.Parse(json.ToArray());
                Append(result, document.RootElement);
            }
            return result.ToString();
        }
        finally
        {
            tinyasr_file_free(file);
        }
    }

    public void Dispose()
    {
        if (session != 0)
            tinyasr_session_free(session);
        session = 0;
        if (model != 0)
            tinyasr_free(model);
        model = 0;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static extern uint tinyasr_version();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint tinyasr_file_new(nint model, [MarshalAs(UnmanagedType.LPUTF8Str)] string language,
        uint beam, [Out] byte[] error, nuint length);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe void tinyasr_file_push(nint file, float* pcm, nuint samples);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void tinyasr_file_finish(nint file);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint tinyasr_file_next(nint file);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void tinyasr_file_free(nint file);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint tinyasr_load_file([MarshalAs(UnmanagedType.LPUTF8Str)] string speech,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string vad, [Out] byte[] error, nuint length);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void tinyasr_set_threads(nint model, uint threads);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint tinyasr_session_new(nint model, [MarshalAs(UnmanagedType.LPUTF8Str)] string language,
        nint clock, uint beam, int lowCpu, [Out] byte[] error, nuint length);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void tinyasr_session_set_context(nint session, [MarshalAs(UnmanagedType.LPUTF8Str)] string title,
        nint description, nint caption, float score);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe nint tinyasr_session_push(nint session, float* pcm, nuint length);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void tinyasr_session_free(nint session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void tinyasr_free(nint model);
}
