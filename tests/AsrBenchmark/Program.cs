using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NekoHelper.App;

if (args is ["numbers" or "numbers-low" or "numbers-vosk" or "numbers-check"])
{
    await NumberSpeech.Run(args[0]);
    return;
}

if (args.Length != 1 || args[0] is not ("vosk" or "wake" or "tiny" or "low" or "check" or "hints" or "hints-low" or "quiet" or "quiet-low" or "quiet-off" or "quiet-low-off"))
    throw new ArgumentException("Expected vosk, wake, tiny, low, hints, hints-low, quiet, quiet-off, quiet-low, quiet-low-off or check.");
string variant = args[0];
bool hints = variant is "hints" or "hints-low";
bool tiny = hints || variant is "tiny" or "low";
bool dedicated = variant == "wake";
string folder = Path.GetFullPath("artifacts/asr-compare");
var samples = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(Path.Combine(folder, "samples.json")))!;
if (variant.StartsWith("quiet", StringComparison.Ordinal))
{
    await QuietSpeech.Run(folder, samples, variant.Contains("-low"), variant.EndsWith("-off", StringComparison.Ordinal) ? 0 : VoiceSignal.DefaultBoostDb);
    return;
}
if (variant == "check")
{
    QuietSpeech.CheckSignal();
    await CheckContinuousInput();
    return;
}
string path = (tiny ? TinyAsr.FindModel() : VoiceInput.FindModel()) ?? throw new FileNotFoundException(variant);
var names = CommandText.DefaultWakePhrases.OrderByDescending(name => name.Length).ToArray();
using var process = Process.GetCurrentProcess();
double WorkingSet()
{
    process.Refresh();
    return process.WorkingSet64 / 1048576d;
}
double baseline = WorkingSet();
var sw = Stopwatch.StartNew();
// The same production decoder used by Nika. Never start the microphone, UI or command dispatcher.
var engine = variant switch
{
    "tiny" or "hints" => VoiceEngine.TinyAsr,
    "low" or "hints-low" => VoiceEngine.TinyAsrLowCpu,
    _ => VoiceEngine.Vosk
};
using var input = await VoiceInput.CreateAsync(path, -1, dedicated || hints ? names : null, false, engine);
double loadMs = sw.Elapsed.TotalMilliseconds;
double loaded = WorkingSet() - baseline;
if (dedicated && !input.DedicatedWakeActive)
    throw new InvalidOperationException("Vosk grammar unavailable");
Console.WriteLine($"{variant}: loaded in {loadMs:F0} ms, +{loaded:F1} MiB. Unsupported: {string.Join(", ", input.UnsupportedWakePhrases)}");
input.CollectCommandTiming = false;
int position = 0;
double? firstWake = null, lastFinal = null;
var finals = new List<string>();
input.Transcript += (text, final, alternatives, _, _) =>
{
    if (final && text.Length != 0)
    {
        finals.Add(text);
        lastFinal = position / 32d;
    }
    if (final)
        text = CommandText.PreferWakeTranscript(text, alternatives, names);
    if (CommandText.TryStripConfiguredWake(CommandText.CleanTranscript(text), names, out _))
        firstWake ??= position / 32d;
};
var block = new byte[3200];
var groups = new List<object>();
var results = new List<object>();
foreach (string group in new[] { "silence", "wake", "negative", "command", "noise", "real" })
{
    if (dedicated && group is "command" or "noise")
        continue;
    if (hints && group is not ("wake" or "negative"))
        continue;
    var latencies = new List<double>();
    double seconds = 0, cpu = 0, elapsed = 0;
    foreach (var sample in samples.Where(x => x.group == group))
    {
        input.EndCommandListening();
        input.ResetAudio();
        firstWake = lastFinal = null;
        finals.Clear();
        var data = File.ReadAllBytes(Path.Combine(folder, sample.file));
        int original = data.Length;
        // Allow both decoders to endpoint naturally. Exclude added silence from CPU measurements.
        if (group != "silence")
            Array.Resize(ref data, original + (group == "real" ? 4 : 2) * 32000);
        seconds += original / 32000d;
        var cpuStart = process.TotalProcessorTime;
        sw.Restart();
        position = 0;
        while (position < data.Length)
        {
            int count = Math.Min(block.Length, (position < original ? original : data.Length) - position);
            Buffer.BlockCopy(data, position, block, 0, count);
            position += count;
            long start = Stopwatch.GetTimestamp();
            input.ProcessAudio(block, count);
            if (position <= original)
                latencies.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (position == original)
            {
                elapsed += sw.Elapsed.TotalSeconds;
                cpu += (process.TotalProcessorTime - cpuStart).TotalSeconds;
            }
        }
        results.Add(new { sample.file, group, sample.speaker, sample.@ref, text = string.Join(" ", finals),
            wakeMs = firstWake, endMs = lastFinal - (original / 32d - 1600), pieces = finals.Count });
    }
    latencies.Sort();
    double p99 = latencies[(int)(latencies.Count * 0.99)];
    var memory = WorkingSet() - baseline;
    groups.Add(new { group, seconds, cpu, elapsed, memory, p99, max = latencies[^1], late = latencies.Count(v => v > 100) });
    Console.WriteLine($"{group}: {seconds:F1}s / cpu {cpu:F2}s / wall {elapsed:F2}s / +{memory:F1} MiB / p99 {p99:F1} ms");
}
var report = new { variant, loadMs, loaded, groups, results };
File.WriteAllText(Path.Combine(folder, variant + ".json"), JsonSerializer.Serialize(report));

async Task CheckContinuousInput()
{
    var file = samples.First(s => s.group == "command" && s.@ref == "включи музыку");
    var phrase = File.ReadAllBytes(Path.Combine(folder, file.file));
    var longFile = samples.First(s => s.group == "command" && s.@ref.StartsWith("открой стим потом", StringComparison.Ordinal));
    var longPhrase = File.ReadAllBytes(Path.Combine(folder, longFile.file));
    var shortcut = new Shortcut(System.Windows.Input.Key.X, System.Windows.Input.ModifierKeys.Alt);
    if (new OverlaySettings(shortcut, shortcut, 0.9).SpeechEngine != VoiceEngine.TinyAsrOnly ||
        JsonSerializer.Deserialize<OverlaySettings>("{}")!.SpeechEngine != VoiceEngine.TinyAsrOnly ||
        JsonSerializer.Deserialize<OverlaySettings>("""{"SpeechEngine":0}""")!.SpeechEngine != VoiceEngine.Vosk)
        throw new InvalidOperationException("Unexpected default or overwrote an explicit Vosk selection");
    bool whisperInstalled = WhisperCommandRecognizer.Find(VoiceEngine.Vosk) is not null;
    Console.WriteLine($"Whisper available for hybrid modes: {whisperInstalled}");
    foreach (var mode in Enum.GetValues<VoiceEngine>())
    {
        var saved = new OverlaySettings(shortcut, shortcut, 0.9, SpeechEngine: mode);
        var restored = JsonSerializer.Deserialize<OverlaySettings>(JsonSerializer.Serialize(saved))!;
        if (restored.SpeechEngine != mode)
            throw new InvalidOperationException($"Failed to restore {mode}");
        bool onlyTiny = mode is VoiceEngine.TinyAsrOnly or VoiceEngine.TinyAsrOnlyLowCpu;
        var whisper = WhisperCommandRecognizer.Find(restored.SpeechEngine);
        if ((whisper is not null) != (whisperInstalled && !onlyTiny))
            throw new InvalidOperationException($"Unexpected Whisper routing for {mode}");
        string? directory = mode == VoiceEngine.Vosk ? VoiceInput.FindModel() : TinyAsr.FindModel();
        string[]? context = mode == VoiceEngine.Vosk ? null : CommandText.DefaultWakePhrases.ToArray();
        // Exercise the audio buffer for hybrid modes even on machines without Whisper.
        using var stream = await VoiceInput.CreateAsync(directory ?? throw new FileNotFoundException(), -1, context, !onlyTiny, mode);
        stream.Signal.BoostDb = restored.VoiceBoostDb;
        if (onlyTiny && stream.EngineName != "TinyASR")
            throw new InvalidOperationException($"Wrong engine for {mode}");
        var recognized = new List<string>();
        stream.Transcript += (text, final, _, audio, timing) =>
        {
            if (onlyTiny && audio is not null)
                throw new InvalidOperationException($"{mode} retained audio for Whisper");
            if (!final || string.IsNullOrWhiteSpace(text)) return;
            if ((!onlyTiny && audio is not { Length: > 0 and <= 320000 }) || timing?.Engine != stream.EngineName)
                throw new InvalidOperationException("Missing command audio or timing");
            recognized.Add(CommandText.CleanTranscript(text).ToLowerInvariant());
        };
        var buffer = new byte[3200];
        void Feed(byte[] data)
        {
            for (int i = 0; i < data.Length; i += buffer.Length)
            {
                int n = Math.Min(data.Length - i, buffer.Length);
                Buffer.BlockCopy(data, i, buffer, 0, n);
                stream.ProcessAudio(buffer, n);
            }
        }
        // The first 200 ms of a synthetic phrase are silence. Speech starts
        // 100 ms before the idle rollover, then continues into the new session.
        Feed(new byte[597 * 3200]);
        for (int i = 0; i < 2; i++)
        {
            Feed(phrase);
            Feed(new byte[3 * 32000]);
        }
        Console.WriteLine($"{mode} continuous: {string.Join(" | ", recognized)}");
        if (recognized.Count != 2 || recognized.Any(t => !t.Contains("музык", StringComparison.Ordinal)))
            throw new InvalidOperationException("Lost or duplicated a command across an idle boundary");
        if (onlyTiny)
        {
            recognized.Clear();
            Feed(longPhrase);
            Feed(new byte[3 * 32000]);
            string text = string.Join(" ", recognized);
            Console.WriteLine($"{mode} long: {text}");
            var parts = SpokenCommandQueue.Split(text);
            if (parts.Length != 3 || !parts[0].Contains("открой") || !parts[1].Contains("музык") ||
                !parts[2].Contains("громкост") || !(parts[2].Contains("20") || parts[2].Contains("двадцать")))
                throw new InvalidOperationException($"Incomplete long command for {mode}");
        }
    }
}

record Sample(string file, string group, string speaker, string @ref);
