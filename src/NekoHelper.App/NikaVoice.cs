using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace NekoHelper.App;

internal sealed class NikaVoice : IDisposable
{
    private WaveOutEvent? output;
    private WaveFileReader? source;
    private WaveOutEvent? speakingOutput;
    private float speechPeak;

    public event Action? SpeechStarted;
    public bool IsSpeaking => speakingOutput?.PlaybackState == PlaybackState.Playing;
    public float SpeechPeak => IsSpeaking ? Volatile.Read(ref speechPeak) : 0;
    private CancellationTokenSource? synthesis;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim workerGate = new(1);
    private Process? worker;
    private readonly Dictionary<string, byte[]> listeningAudio = new(StringComparer.Ordinal);
    private string? lastListeningPhrase;
    private int preparationVersion;

    internal const string OriginalListeningPhrase = "М? Я слушаю.";
    internal static readonly string[] DefaultListeningPhrases = ["Слушаю.", "Да?", OriginalListeningPhrase];

    private static readonly string[] Roots = new[]
    {
        AppContext.BaseDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoHelper"),
        LocalProject.Root
    }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string? FindFile(params string[] parts) =>
        Roots.Select(root => Path.Combine(root, Path.Combine(parts))).FirstOrDefault(File.Exists);

    private static string? ListeningClip => FindFile("models", "silero", "listening.wav");
    private static string? Python => FindFile(".tools", "silero", "venv", "Scripts", "python.exe");
    private static string? Script => FindFile("scripts", "render-nika-voice.py");
    private static string? Model => FindFile("models", "silero", "v5_6_ru.pt");

    public bool Available => Python is not null && Script is not null && Model is not null;
    public bool ListeningAvailable => ListeningClip is not null;

    public async Task WarmUpAsync()
    {
        if (!Available || lifetime.IsCancellationRequested)
            return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await workerGate.WaitAsync(timeout.Token);
            try { await EnsureWorkerAsync(timeout.Token); }
            finally { workerGate.Release(); }
        }
        catch (Exception error) when (IsVoiceError(error))
        {
            Debug.WriteLine(error.Message);
        }
    }

    public async Task<int> PrepareListeningAsync(IReadOnlyList<string> phrases)
    {
        int version = ++preparationVersion;
        foreach (string phrase in listeningAudio.Keys.Except(phrases).ToArray())
            listeningAudio.Remove(phrase);
        if (!Available || lifetime.IsCancellationRequested)
            return ReadyListeningCount(phrases);
        await WarmUpAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        foreach (string phrase in phrases)
        {
            if (version != preparationVersion || timeout.IsCancellationRequested)
                break;
            if (IsListeningReady(phrase))
                continue;
            try
            {
                byte[] audio = await RenderAsync(phrase, timeout.Token);
                if (audio.Length > 0 && version == preparationVersion)
                    listeningAudio[phrase] = audio;
            }
            catch (Exception error) when (IsVoiceError(error))
            {
                Debug.WriteLine(error.Message);
                break;
            }
        }
        return ReadyListeningCount(phrases);
    }

    private bool IsListeningReady(string phrase) => listeningAudio.ContainsKey(phrase) ||
        (phrase == OriginalListeningPhrase && ListeningAvailable);

    private int ReadyListeningCount(IEnumerable<string> phrases) => phrases.Count(IsListeningReady);

    public bool PlayListening(IReadOnlyList<string> phrases, double volume, Action<string, TimeSpan> beforePlayback)
    {
        if (volume <= 0)
            return false;
        string[] ready = phrases.Where(IsListeningReady).ToArray();
        if (ready.Length > 1)
            ready = ready.Where(phrase => phrase != lastListeningPhrase).ToArray();
        string? phrase = ready.Length > 0 ? ready[Random.Shared.Next(ready.Length)] : null;
        Func<WaveFileReader> open;
        if (phrase is not null && listeningAudio.TryGetValue(phrase, out byte[]? audio))
            open = () => new WaveFileReader(new MemoryStream(audio, writable: false));
        else if (ListeningClip is { } clip)
            open = () => new WaveFileReader(clip);
        else
            return false;
        synthesis?.Cancel();
        lastListeningPhrase = phrase;
        return Play(open, volume, duration => beforePlayback(phrase ?? OriginalListeningPhrase, duration), latency: 60);
    }

    public async Task SpeakAsync(string text, double volume, Action<TimeSpan> beforePlayback, Func<bool>? canPlay = null)
    {
        if (!Available || lifetime.IsCancellationRequested || volume <= 0)
            return;

        synthesis?.Cancel();
        using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        current.CancelAfter(TimeSpan.FromSeconds(30));
        synthesis = current;
        try
        {
            byte[] audio = await RenderAsync(text, current.Token);
            if (audio.Length > 0 && !current.IsCancellationRequested && canPlay?.Invoke() != false)
                Play(() => new WaveFileReader(new MemoryStream(audio, writable: false)), volume, beforePlayback);
        }
        catch (Exception error) when (IsVoiceError(error))
        {
            Debug.WriteLine(error.Message);
        }
        finally
        {
            if (synthesis == current)
                synthesis = null;
        }
    }

    internal async Task<bool> PreviewAsync(string text, string speaker, double tempo, double pitch, double volume,
        Action<TimeSpan> beforePlayback)
    {
        Stop();
        using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        current.CancelAfter(TimeSpan.FromSeconds(30));
        synthesis = current;
        try
        {
            string? ffmpeg = tempo == 1 && pitch == 0 ? null : ScreenRecording.ResolveTool();
            byte[] audio = await RenderAsync(new { text, speaker, tempo, pitch, ffmpeg }, current.Token);
            return audio.Length > 0 && !current.IsCancellationRequested &&
                Play(() => new WaveFileReader(new MemoryStream(audio, writable: false)), volume, beforePlayback);
        }
        catch (Exception error) when (IsVoiceError(error))
        {
            Debug.WriteLine(error.Message);
            return false;
        }
        finally
        {
            if (synthesis == current)
                synthesis = null;
        }
    }

    private async Task<byte[]> RenderAsync(object request, CancellationToken token)
    {
        await workerGate.WaitAsync(token);
        try
        {
            var process = await EnsureWorkerAsync(token);
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            string? reply = await process.StandardOutput.ReadLineAsync(token);
            if (reply is null)
                throw new IOException("Процесс озвучки завершился.");
            return Convert.FromBase64String(reply);
        }
        catch (Exception error) when (IsVoiceError(error))
        {
            CloseWorker();
            throw;
        }
        finally { workerGate.Release(); }
    }

    private async Task<Process> EnsureWorkerAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (worker is { HasExited: false } running)
            return running;
        CloseWorker();
        if (Python is not { } python || Script is not { } script || Model is not { } model)
            throw new FileNotFoundException("Файлы голоса Xenia недоступны.");
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.ArgumentList.Add(script);
        start.ArgumentList.Add("--worker");
        start.ArgumentList.Add(Path.GetDirectoryName(model)!);
        var process = Process.Start(start) ?? throw new InvalidOperationException("Silero не запустился.");
        worker = process;
        try
        {
            process.ErrorDataReceived += (_, args) => Debug.WriteLine(args.Data);
            process.BeginErrorReadLine();
            if (await process.StandardOutput.ReadLineAsync(token) != "ready")
                throw new IOException("Silero не загрузил голосовую модель.");
            return process;
        }
        catch (Exception error) when (IsVoiceError(error))
        {
            CloseWorker();
            throw;
        }
    }

    private static bool IsVoiceError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or
            OperationCanceledException or FormatException or System.ComponentModel.Win32Exception;

    private void CloseWorker()
    {
        if (worker is not { } process)
            return;
        worker = null;
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Debug.WriteLine(error.Message);
        }
        finally { process.Dispose(); }
    }

    public bool PlayClip(string path, double volume, Action<TimeSpan> beforePlayback)
    {
        if (volume <= 0 || lifetime.IsCancellationRequested)
            return false;
        synthesis?.Cancel();
        return Play(() => new WaveFileReader(path), volume, beforePlayback, latency: 60);
    }

    private bool Play(Func<WaveFileReader> open, double volume, Action<TimeSpan> beforePlayback, int latency = 100)
    {
        StopPlayback();
        try
        {
            source = open();
            output = new WaveOutEvent { Volume = (float)volume, DesiredLatency = latency };
            var playing = output;
            var samples = source.ToSampleProvider();
            var meter = new MeteringSampleProvider(samples, samples.WaveFormat.SampleRate / 30);
            meter.StreamVolume += (_, args) =>
            {
                if (ReferenceEquals(Volatile.Read(ref speakingOutput), playing))
                    Volatile.Write(ref speechPeak, args.MaxSampleValues.Max());
            };
            output.Init(meter);
            beforePlayback(source.TotalTime + TimeSpan.FromMilliseconds(150));
            Volatile.Write(ref speechPeak, 0);
            Volatile.Write(ref speakingOutput, playing);
            output.Play();
            SpeechStarted?.Invoke();
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or NAudio.MmException)
        {
            StopPlayback();
            return false;
        }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        Stop();
        CloseWorker();
    }

    public void Stop()
    {
        synthesis?.Cancel();
        StopPlayback();
    }

    private void StopPlayback()
    {
        Volatile.Write(ref speakingOutput, null);
        output?.Dispose();
        source?.Dispose();
        output = null;
        source = null;
    }
}
