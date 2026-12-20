using System.IO;
using System.Text.Json;
using NAudio.Wave;
using Vosk;

namespace NekoHelper.App;

internal sealed record VoiceMicrophone(string Id, string Label, int? DeviceNumber);

internal sealed class VoiceInput(string modelPath, int deviceNumber) : IDisposable
{
    private readonly Model model = new(modelPath);
    private VoskRecognizer? recognizer;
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
        recognizer = new VoskRecognizer(model, 16000);
        recognizer.SetMaxAlternatives(3);
        microphone.DataAvailable += Receive;
        microphone.RecordingStopped += (_, e) => { if (e.Exception is { } error) Failed?.Invoke(error); };
        microphone.StartRecording();
    }

    private void Receive(object? sender, WaveInEventArgs e)
    {
        try
        {
            lock (gate)
            {
                if (disposed || recognizer is null || Environment.TickCount64 < ignoreAudioUntil)
                    return;
                if (e.BytesRecorded == 0)
                    return;
                if (Transcript is not null)
                {
                    utterance.Enqueue(e.Buffer.AsSpan(0, e.BytesRecorded).ToArray());
                    utteranceBytes += e.BytesRecorded;
                    while (utteranceBytes > 32000 * 10)
                        utteranceBytes -= utterance.Dequeue().Length;
                }
                bool final = recognizer.AcceptWaveform(e.Buffer, e.BytesRecorded);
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
        }
        catch (Exception error)
        {
            Failed?.Invoke(error);
        }
    }

    public void IgnorePlayback(TimeSpan duration)
    {
        lock (gate)
        {
            if (disposed)
                return;
            ignoreAudioUntil = Environment.TickCount64 + (long)duration.TotalMilliseconds;
            recognizer?.Reset();
            utterance.Clear();
            utteranceBytes = 0;
            lastPartial = string.Empty;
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
        model.Dispose();
    }
}
