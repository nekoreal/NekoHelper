using System.Diagnostics;
using System.IO;
using System.Text;
using NAudio.Wave;

namespace NekoHelper.App;

internal sealed class NikaVoice : IDisposable
{
    private WaveOutEvent? output;
    private WaveFileReader? source;
    private CancellationTokenSource? synthesis;

    private static string? ListeningClip => new[] { AppContext.BaseDirectory, Environment.CurrentDirectory }
        .Select(root => Path.Combine(root, "models", "silero", "listening.wav")).FirstOrDefault(File.Exists);

    public bool Available => ListeningClip is not null;

    public void PlayListening(double volume, Action<TimeSpan> beforePlayback)
    {
        synthesis?.Cancel();
        if (volume <= 0 || ListeningClip is not { } clip)
            return;
        Play(() => new WaveFileReader(clip), volume, beforePlayback);
    }

    public async Task SpeakAsync(string text, double volume, Action<TimeSpan> beforePlayback)
    {
        string python = Path.GetFullPath(Path.Combine(".tools", "silero", "venv", "Scripts", "python.exe"));
        string script = Path.GetFullPath(Path.Combine("scripts", "render-nika-voice.py"));
        if (!File.Exists(python) || !File.Exists(script))
            return;

        synthesis?.Cancel();
        using var current = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        synthesis = current;
        try
        {
            byte[] audio = await RenderAsync(python, script, text, current.Token);
            if (!current.IsCancellationRequested)
                Play(() => new WaveFileReader(new MemoryStream(audio, writable: false)), volume, beforePlayback);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
                                     OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            Debug.WriteLine(error.Message);
        }
        finally
        {
            if (synthesis == current)
                synthesis = null;
        }
    }

    private static async Task<byte[]> RenderAsync(string python, string script, string text, CancellationToken token)
    {
        string folder = Directory.CreateTempSubdirectory("nika-speech-").FullName;
        try
        {
            string wave = Path.Combine(folder, "response.wav");
            var start = new ProcessStartInfo(python)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false)
            };
            start.Environment["PYTHONIOENCODING"] = "utf-8";
            start.ArgumentList.Add(script);
            start.ArgumentList.Add(wave);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Silero не запустился.");
            Task<string> errors = process.StandardError.ReadToEndAsync();
            try
            {
                await process.StandardInput.WriteAsync(text.AsMemory(), token).ConfigureAwait(false);
                process.StandardInput.Close();
                await process.WaitForExitAsync(token).ConfigureAwait(false);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
            }
            string stderr = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(stderr);
            return await File.ReadAllBytesAsync(wave, token).ConfigureAwait(false);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private void Play(Func<WaveFileReader> open, double volume, Action<TimeSpan> beforePlayback)
    {
        StopPlayback();
        try
        {
            source = open();
            output = new WaveOutEvent { Volume = (float)volume, DesiredLatency = 100 };
            output.Init(source);
            beforePlayback(source.TotalTime + TimeSpan.FromMilliseconds(150));
            output.Play();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or NAudio.MmException)
        {
            StopPlayback();
        }
    }

    public void Dispose()
    {
        synthesis?.Cancel();
        StopPlayback();
    }

    private void StopPlayback()
    {
        output?.Dispose();
        source?.Dispose();
        output = null;
        source = null;
    }
}
