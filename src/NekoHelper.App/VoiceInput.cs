using System.Buffers;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.Wave;
using Vosk;

namespace NekoHelper.App;

internal sealed record VoiceMicrophone(string Id, string Label, int? DeviceNumber);

// Values are persisted in overlay.json.
internal enum VoiceEngine { Vosk = 0, TinyAsr = 1, TinyAsrLowCpu = 2, TinyAsrOnly = 3, TinyAsrOnlyLowCpu = 4 }

internal sealed class VoiceInput(string modelPath, int deviceNumber, string[]? wakePhrases, bool captureCommandAudio) : IDisposable
{
    private Model? model;
    private TinyAsr? tiny;
    private volatile ShortNumberReply? numberReply;
    private VoskRecognizer? recognizer;
    private VoskRecognizer? wakeRecognizer;
    private bool commandListening;
    private bool processingCommands;
    private long wakeListenUntil;
    private string? previousWakePartial;
    private readonly AudioHistory wakeBuffer = new(76800);
    private static readonly JsonSerializerOptions GrammarJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly string[] IdleControls =
    [
        "стоп", "стой", "нет", "отмена", "отмени", "не выключай", "не выключай компьютер",
        "отмени выключение", "отмени выключение компьютера",
        "отмени остальные команды", "отменить остальные команды", "отмени очередь"
    ];

    public bool DedicatedWakeActive => wakeRecognizer is not null;
    public string[] UnsupportedWakePhrases { get; private set; } = [];

    public void SetCommandListening(bool value) => Volatile.Write(ref commandListening, value);
    internal void SetNumberReply(Action<string>? onNumber) =>
        numberReply = tiny is not null && onNumber is not null ? new ShortNumberReply(onNumber) : null;
    private readonly WaveInEvent microphone = new()
    {
        DeviceNumber = deviceNumber,
        WaveFormat = new WaveFormat(16000, 16, 1),
        BufferMilliseconds = 100
    };
    private readonly object gate = new();
    internal VoiceSignal Signal { get; } = new();
    private bool disposed;
    private long ignoreAudioUntil;
    private string lastPartial = string.Empty;
    private readonly AudioHistory? utterance = captureCommandAudio ? new(32000 * 10) : null;
    public volatile bool CollectCommandTiming = true;
    private TimeSpan recognitionTime;
    public string EngineName => tiny is null ? "Vosk" : "TinyASR";
    private long lastPartialAt;
    public event Action<string, bool, IReadOnlyList<string>, byte[]?, VoiceCommandTiming?>? Transcript;
    public event Action<Exception>? Failed;

    public static IReadOnlyList<VoiceMicrophone> ListMicrophones()
    {
        var devices = new List<VoiceMicrophone> { new(string.Empty, "Микрофон Windows по умолчанию", -1) };
        var duplicates = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int count = WaveInEvent.DeviceCount;
        for (int index = 0; index < count; index++)
        {
            try
            {
                string name = WaveInEvent.GetCapabilities(index).ProductName;
                int occurrence = duplicates.GetValueOrDefault(name) + 1;
                duplicates[name] = occurrence;
                devices.Add(new($"{name}|{occurrence}", occurrence == 1 ? name : $"{name} ({occurrence})", index));
            }
            catch (NAudio.MmException)
            {
                // A device may have been disconnected while the list was being read.
            }
        }
        return devices;
    }

    public static string? FindModel()
    {
        const string name = "vosk-model-small-ru-0.22";
        string?[] paths = [Environment.GetEnvironmentVariable("NEKOHELPER_VOSK_MODEL"),
            Path.Combine(AppContext.BaseDirectory, "models", name),
            LocalProject.Root is { } root ? Path.Combine(root, "models", name) : null,
            Path.Combine(Environment.CurrentDirectory, "models", name),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoHelper", "models", name)];
        return paths.FirstOrDefault(path => path is not null && File.Exists(Path.Combine(path, "am", "final.mdl")));
    }

    // Both loading the acoustic model and constructing the decoder can take a while.
    // Do both on the same worker, before the UI subscribes and starts the microphone.
    public static Task<VoiceInput> CreateAsync(string modelPath, int deviceNumber, string[]? wakePhrases, bool captureCommandAudio,
        VoiceEngine engine = VoiceEngine.Vosk) =>
        Task.Run(() =>
        {
            var input = new VoiceInput(modelPath, deviceNumber, wakePhrases, captureCommandAudio);
            try
            {
                if (engine is VoiceEngine.TinyAsr or VoiceEngine.TinyAsrLowCpu or VoiceEngine.TinyAsrOnly or VoiceEngine.TinyAsrOnlyLowCpu)
                    input.tiny = new TinyAsr(modelPath, engine is VoiceEngine.TinyAsrLowCpu or VoiceEngine.TinyAsrOnlyLowCpu, wakePhrases);
                else
                {
                    input.model = new Model(modelPath);
                    input.InitializeRecognizer();
                }
                return input;
            }
            catch
            {
                input.Dispose();
                throw;
            }
        });

    public void Start()
    {
        microphone.DataAvailable += Receive;
        microphone.RecordingStopped += (_, e) => { if (e.Exception is { } error) Failed?.Invoke(error); };
        microphone.StartRecording();
    }

    private void InitializeRecognizer()
    {
        if (wakePhrases is { Length: > 0 } && File.Exists(Path.Combine(modelPath, "graph", "Gr.fst")))
        {
            string[] supported = wakePhrases.Where(IsInVocabulary).ToArray();
            UnsupportedWakePhrases = wakePhrases.Except(supported, StringComparer.Ordinal).ToArray();
            if (supported.Length > 0)
            {
                var grammar = supported.Concat(supported.Select(phrase => "эй " + phrase).Where(IsInVocabulary))
                    .Concat(IdleControls.Where(IsInVocabulary)).Append("[unk]").Distinct();
                string json = JsonSerializer.Serialize(grammar, GrammarJson);
                // Vosk 0.3.38's managed grammar constructor uses ANSI on Windows.
                var handle = CreateWakeRecognizer(ModelHandle(model!), 16000, json);
                if (handle != IntPtr.Zero)
                    wakeRecognizer = WrapRecognizer(handle);
            }
        }
        if (wakeRecognizer is null)
            EnsureCommandRecognizer();
    }

    private void Receive(object? sender, WaveInEventArgs e)
    {
        try
        {
            lock (gate)
            {
                if (disposed || e.BytesRecorded <= 0 || e.BytesRecorded > e.Buffer.Length || (e.BytesRecorded & 1) != 0)
                    return;
                // Reset on the audio thread, once, after the last playback interval.
                long until = Volatile.Read(ref ignoreAudioUntil);
                if (until != 0)
                {
                    if (Environment.TickCount64 < until || Interlocked.CompareExchange(ref ignoreAudioUntil, 0, until) != until)
                        return;
                    ResetAudio();
                }
                ProcessAudio(e.Buffer, e.BytesRecorded);
            }
        }
        catch (Exception error)
        {
            Failed?.Invoke(error);
        }
    }

    private bool IsInVocabulary(string phrase) =>
        phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => FindModelWord(ModelHandle(model!), word) >= 0);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "handle")]
    private static extern ref HandleRef ModelHandle(Model model);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern VoskRecognizer WrapRecognizer(IntPtr handle);

    [DllImport("libvosk", EntryPoint = "vosk_recognizer_new_grm", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CreateWakeRecognizer(HandleRef model, float sampleRate,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string grammar);

    [DllImport("libvosk", EntryPoint = "vosk_model_find_word", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FindModelWord(HandleRef model, [MarshalAs(UnmanagedType.LPUTF8Str)] string word);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "handle")]
    private static extern ref HandleRef RecognizerHandle(VoskRecognizer recognizer);

    [DllImport("libvosk", EntryPoint = "vosk_recognizer_accept_waveform", CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int AcceptWaveform(HandleRef recognizer, byte* buffer, int length);

    private static unsafe bool Decode(VoskRecognizer recognizer, byte[] buffer, int length)
    {
        // Keep the PCM buffer pinned only for the synchronous native call.
        fixed (byte* samples = buffer)
        {
            int result = AcceptWaveform(RecognizerHandle(recognizer), samples, length);
            if (result < 0)
                throw new InvalidOperationException("Vosk failed to decode the audio buffer.");
            return result == 1;
        }
    }

    private VoskRecognizer EnsureCommandRecognizer()
    {
        if (recognizer is null)
        {
            recognizer = new VoskRecognizer(model!, 16000);
            recognizer.SetMaxAlternatives(3);
        }
        return recognizer;
    }

    internal void ProcessAudio(byte[] buffer, int length)
    {
        numberReply?.Capture(buffer.AsSpan(0, length));
        Signal.Process(buffer.AsSpan(0, length));
        if (wakeRecognizer is null)
        {
            ProcessCommandAudio(buffer, length);
            return;
        }

        bool listen = Volatile.Read(ref commandListening) || Environment.TickCount64 < Volatile.Read(ref wakeListenUntil);
        if (processingCommands != listen)
        {
            processingCommands = listen;
            ResetRecognizers();
        }

        if (processingCommands)
        {
            ProcessCommandAudio(buffer, length);
            return;
        }

        wakeBuffer.Append(buffer, length);

        bool final = Decode(wakeRecognizer, buffer, length);
        using var result = JsonDocument.Parse(final ? wakeRecognizer.Result() : wakeRecognizer.PartialResult());
        string text = result.RootElement.GetProperty(final ? "text" : "partial").GetString() ?? "";
        bool stable = final || text == previousWakePartial;
        previousWakePartial = final ? null : text;

        int unknown = text.IndexOf(" [unk]", StringComparison.Ordinal);
        string wake = unknown < 0 ? text : text[..unknown];
        if (stable && CommandText.TryStripConfiguredWake(wake, wakePhrases!, out string rest) && rest.Length == 0)
        {
            Volatile.Write(ref wakeListenUntil, Environment.TickCount64 + 8000);
            processingCommands = true;
            EnsureCommandRecognizer().Reset();
            wakeRecognizer.Reset();
            Transcript?.Invoke(wake, false, [], null, null);
            foreach (var chunk in wakeBuffer.Chunks)
                ProcessCommandAudio(chunk.Buffer, chunk.Length);
            wakeBuffer.Clear();
            return;
        }

        if (!final)
            return;
        if (IdleControls.Contains(text, StringComparer.Ordinal))
            Transcript?.Invoke(text, true, [], null, null);
        wakeBuffer.Clear();
    }

    private (string Text, bool Final, string[] Alternatives) DecodeVosk(byte[] buffer, int length)
    {
        var recognizer = EnsureCommandRecognizer();
        bool final = Decode(recognizer, buffer, length);
        using var result = JsonDocument.Parse(final ? recognizer.Result() : recognizer.PartialResult());
        string[] alternatives = final && result.RootElement.TryGetProperty("alternatives", out var variants)
            ? variants.EnumerateArray().Select(item => item.GetProperty("text").GetString() ?? string.Empty).ToArray()
            : [];
        string text = alternatives.FirstOrDefault() ??
            (result.RootElement.TryGetProperty(final ? "text" : "partial", out var field) ? field.GetString() : null) ?? string.Empty;
        return (text, final, alternatives);
    }

    private void ProcessCommandAudio(byte[] buffer, int length)
    {
        if (Transcript is not null)
            utterance?.Append(buffer, length);
        bool collectTiming = CollectCommandTiming;
        long started = collectTiming ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        (string text, bool final, string[] alternatives) = tiny is null
            ? DecodeVosk(buffer, length)
            : tiny.Push(buffer.AsSpan(0, length)) is { } update
                ? (update.Text, update.Final, Array.Empty<string>())
                : (lastPartial, false, Array.Empty<string>());
        if (tiny is not null && numberReply is { } reply)
            reply.Push(tiny, buffer.AsSpan(0, length), text, final);
        if (collectTiming)
            recognitionTime += System.Diagnostics.Stopwatch.GetElapsedTime(started);
        else
        {
            recognitionTime = TimeSpan.Zero;
            lastPartialAt = 0;
        }
        if (final || text != lastPartial)
        {
            bool heardSpeech = !string.IsNullOrWhiteSpace(text) || !string.IsNullOrWhiteSpace(lastPartial);
            lastPartial = final ? string.Empty : text;
            byte[]? audio = null;
            if (final)
            {
                if (heardSpeech)
                    audio = utterance?.Copy();
                utterance?.Clear();
            }
            var timing = final && collectTiming ? new VoiceCommandTiming(recognitionTime, lastPartialAt == 0 ? null :
                System.Diagnostics.Stopwatch.GetElapsedTime(lastPartialAt), Engine: EngineName) : null;
            if (final)
            {
                recognitionTime = TimeSpan.Zero;
                lastPartialAt = 0;
            }
            else if (collectTiming && text.Length > 0)
                lastPartialAt = System.Diagnostics.Stopwatch.GetTimestamp();
            Transcript?.Invoke(text, final, alternatives, audio, timing);
        }
    }

    internal void ResetAudio()
    {
        Signal.Reset();
        ResetRecognizers();
    }

    private void ResetRecognizers()
    {
        numberReply?.Reset();
        tiny?.Reset();
        recognizer?.Reset();
        wakeRecognizer?.Reset();
        utterance?.Clear();
        lastPartial = string.Empty;
        recognitionTime = TimeSpan.Zero;
        lastPartialAt = 0;
        wakeBuffer.Clear();
        previousWakePartial = null;
    }

    public void EndCommandListening()
    {
        numberReply = null;
        Volatile.Write(ref commandListening, false);
        Volatile.Write(ref wakeListenUntil, 0);
    }

    public void IgnorePlayback(TimeSpan duration) =>
        Volatile.Write(ref ignoreAudioUntil, Environment.TickCount64 + (long)duration.TotalMilliseconds);

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            wakeBuffer.Clear();
            utterance?.Clear();
        }
        microphone.Dispose();
        recognizer?.Dispose();
        wakeRecognizer?.Dispose();
        model?.Dispose();
        tiny?.Dispose();
    }

    private sealed class AudioHistory(int capacity)
    {
        private readonly Queue<(byte[] Buffer, int Length)> chunks = new();
        private int bytes;

        public IEnumerable<(byte[] Buffer, int Length)> Chunks => chunks;

        public void Append(byte[] buffer, int length)
        {
            while (chunks.Count > 0 && bytes + length > capacity)
                ReturnOldest();

            byte[] rented = ArrayPool<byte>.Shared.Rent(length);
            buffer.AsSpan(0, length).CopyTo(rented);
            chunks.Enqueue((rented, length));
            bytes += length;
        }

        public byte[] Copy()
        {
            var audio = new byte[bytes];
            int offset = 0;
            foreach (var (buffer, length) in chunks)
            {
                buffer.AsSpan(0, length).CopyTo(audio.AsSpan(offset));
                offset += length;
            }
            return audio;
        }

        public void Clear()
        {
            while (chunks.Count > 0)
                ReturnOldest();
        }

        private void ReturnOldest()
        {
            var (buffer, length) = chunks.Dequeue();
            bytes -= length;
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
