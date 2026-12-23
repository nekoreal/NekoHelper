using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.Wave;
using Vosk;

namespace NekoHelper.App;

internal sealed record VoiceMicrophone(string Id, string Label, int? DeviceNumber);

internal sealed class VoiceInput(string modelPath, int deviceNumber, string[]? wakePhrases = null) : IDisposable
{
    private readonly Model model = new(modelPath);
    private VoskRecognizer? recognizer;
    private VoskRecognizer? wakeRecognizer;
    private bool commandListening;
    private bool processingCommands;
    private long wakeListenUntil;
    private string? previousWakePartial;
    private readonly Queue<byte[]> wakeBuffer = new();
    private int wakeBytes;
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
    private readonly WaveInEvent microphone = new()
    {
        DeviceNumber = deviceNumber,
        WaveFormat = new WaveFormat(16000, 16, 1),
        BufferMilliseconds = 100
    };
    private readonly object gate = new();
    private bool disposed;
    private long ignoreAudioUntil;
    private string lastPartial = string.Empty;
    private readonly Queue<byte[]> utterance = new();
    private int utteranceBytes;
    public event Action<string, bool, IReadOnlyList<string>, byte[]?>? Transcript;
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

    public void Start()
    {
        InitializeRecognizer();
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
                var handle = CreateWakeRecognizer(ModelHandle(model), 16000, json);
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
                if (disposed || Environment.TickCount64 < ignoreAudioUntil || e.BytesRecorded == 0)
                    return;
                ProcessAudio(e.Buffer, e.BytesRecorded);
            }
        }
        catch (Exception error)
        {
            Failed?.Invoke(error);
        }
    }

    private bool IsInVocabulary(string phrase) =>
        phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => FindModelWord(ModelHandle(model), word) >= 0);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "handle")]
    private static extern ref HandleRef ModelHandle(Model model);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern VoskRecognizer WrapRecognizer(IntPtr handle);

    [DllImport("libvosk", EntryPoint = "vosk_recognizer_new_grm", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CreateWakeRecognizer(HandleRef model, float sampleRate,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string grammar);

    [DllImport("libvosk", EntryPoint = "vosk_model_find_word", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FindModelWord(HandleRef model, [MarshalAs(UnmanagedType.LPUTF8Str)] string word);

    private VoskRecognizer EnsureCommandRecognizer()
    {
        if (recognizer is null)
        {
            recognizer = new VoskRecognizer(model, 16000);
            recognizer.SetMaxAlternatives(3);
        }
        return recognizer;
    }

    private void ProcessAudio(byte[] buffer, int length)
    {
        if (wakeRecognizer is null)
        {
            ProcessCommandAudio(buffer, length);
            return;
        }

        bool listen = Volatile.Read(ref commandListening) || Environment.TickCount64 < wakeListenUntil;
        if (processingCommands != listen)
        {
            processingCommands = listen;
            ResetAudio();
        }

        if (processingCommands)
        {
            ProcessCommandAudio(buffer, length);
            return;
        }

        wakeBuffer.Enqueue(buffer.AsSpan(0, length).ToArray());
        wakeBytes += length;
        while (wakeBytes > 76800 && wakeBuffer.Count > 1)
            wakeBytes -= wakeBuffer.Dequeue().Length;

        bool final = wakeRecognizer.AcceptWaveform(buffer, length);
        using var result = JsonDocument.Parse(final ? wakeRecognizer.Result() : wakeRecognizer.PartialResult());
        string text = result.RootElement.GetProperty(final ? "text" : "partial").GetString() ?? "";
        bool stable = final || text == previousWakePartial;
        previousWakePartial = final ? null : text;

        int unknown = text.IndexOf(" [unk]", StringComparison.Ordinal);
        string wake = unknown < 0 ? text : text[..unknown];
        if (stable && CommandText.TryStripConfiguredWake(wake, wakePhrases!, out string rest) && rest.Length == 0)
        {
            wakeListenUntil = Environment.TickCount64 + 8000;
            processingCommands = true;
            EnsureCommandRecognizer().Reset();
            wakeRecognizer.Reset();
            Transcript?.Invoke(wake, false, [], null);
            foreach (byte[] chunk in wakeBuffer)
                ProcessCommandAudio(chunk, chunk.Length);
            wakeBuffer.Clear();
            wakeBytes = 0;
            return;
        }

        if (!final)
            return;
        if (IdleControls.Contains(text, StringComparer.Ordinal))
            Transcript?.Invoke(text, true, [], null);
        wakeBuffer.Clear();
        wakeBytes = 0;
    }

    private void ProcessCommandAudio(byte[] buffer, int length)
    {
        var recognizer = EnsureCommandRecognizer();
        if (Transcript is not null)
        {
            utterance.Enqueue(buffer.AsSpan(0, length).ToArray());
            utteranceBytes += length;
            while (utteranceBytes > 32000 * 10)
                utteranceBytes -= utterance.Dequeue().Length;
        }
        bool final = recognizer.AcceptWaveform(buffer, length);
        using var result = JsonDocument.Parse(final ? recognizer.Result() : recognizer.PartialResult());
        string[] alternatives = final && result.RootElement.TryGetProperty("alternatives", out var variants)
            ? variants.EnumerateArray().Select(item => item.GetProperty("text").GetString() ?? string.Empty).ToArray()
            : [];
        string text = alternatives.FirstOrDefault() ??
            (result.RootElement.TryGetProperty(final ? "text" : "partial", out var field) ? field.GetString() : null) ?? string.Empty;
        if (final || text != lastPartial)
        {
            bool heardSpeech = !string.IsNullOrWhiteSpace(text) || !string.IsNullOrWhiteSpace(lastPartial);
            lastPartial = final ? string.Empty : text;
            byte[]? audio = null;
            if (final)
            {
                if (heardSpeech)
                {
                    audio = new byte[utteranceBytes];
                    int offset = 0;
                    foreach (byte[] chunk in utterance)
                    {
                        chunk.CopyTo(audio, offset);
                        offset += chunk.Length;
                    }
                }
                utterance.Clear();
                utteranceBytes = 0;
            }
            Transcript?.Invoke(text, final, alternatives, audio);
        }
    }

    private void ResetAudio()
    {
        recognizer?.Reset();
        wakeRecognizer?.Reset();
        utterance.Clear();
        utteranceBytes = 0;
        lastPartial = string.Empty;
        wakeBuffer.Clear();
        wakeBytes = 0;
        previousWakePartial = null;
    }

    public void EndCommandListening()
    {
        Volatile.Write(ref commandListening, false);
        lock (gate)
            wakeListenUntil = 0;
    }

    public void IgnorePlayback(TimeSpan duration)
    {
        lock (gate)
        {
            if (disposed)
                return;
            ignoreAudioUntil = Environment.TickCount64 + (long)duration.TotalMilliseconds;
            ResetAudio();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
        }
        microphone.Dispose();
        recognizer?.Dispose();
        wakeRecognizer?.Dispose();
        model.Dispose();
    }
}
