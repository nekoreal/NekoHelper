using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace NekoHelper.App;

internal sealed class WhisperCommandRecognizer(string executable, string model, string? cudaExecutable)
{
    private const string ModelName = "ggml-large-v3-turbo-q5_0.bin";
    private const uint FailCriticalErrors = 0x0001;
    private static readonly SemaphoreSlim RecognitionSlot = new(1, 1);

    [DllImport("kernel32.dll")]
    private static extern uint GetErrorMode();

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    public static WhisperCommandRecognizer? Find(VoiceEngine engine)
    {
        if (engine is VoiceEngine.TinyAsrOnly or VoiceEngine.TinyAsrOnlyLowCpu)
            return null;

        string current = LocalProject.Root ?? Environment.CurrentDirectory;
        string app = AppContext.BaseDirectory;
        string? executable = new[]
        {
            Path.Combine(app, "whisper", "whisper-cli.exe"),
            Path.Combine(current, ".tools", "whisper", "Release", "whisper-cli.exe")
        }.FirstOrDefault(File.Exists);
        string? model = new[]
        {
            Path.Combine(app, "models", ModelName),
            Path.Combine(current, "models", ModelName)
        }.FirstOrDefault(File.Exists);
        string? cuda = new[]
        {
            Path.Combine(app, "whisper-cuda", "whisper-cli.exe"),
            Path.Combine(current, ".tools", "whisper", "cuda12", "Release", "whisper-cli.exe")
        }.FirstOrDefault(File.Exists);
        return executable is null || model is null ? null : new(executable, model, cuda);
    }

    public async Task<string> RecognizeAsync(byte[] audio, CancellationToken cancellationToken)
    {
        // A cancelled recognition must finish stopping its process before another loads the model.
        await RecognitionSlot.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (cudaExecutable is not null)
            {
                try
                {
                    return await RecognizeAsync(cudaExecutable, true, audio, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                    error is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
                {
                    cudaExecutable = null;
                }
            }
            return await RecognizeAsync(executable, false, audio, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            RecognitionSlot.Release();
        }
    }

    private async Task<string> RecognizeAsync(string engine, bool gpu, byte[] audio, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        string directory = Directory.CreateTempSubdirectory("nika-voice-").FullName;
        try
        {
            string wav = Path.Combine(directory, "command.wav");
            string output = Path.Combine(directory, "result");
            using (var writer = new WaveFileWriter(wav, new WaveFormat(16000, 16, 1)))
                writer.Write(audio, 0, audio.Length);

            var start = new ProcessStartInfo(engine)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            string[] arguments = ["-m", model, "-f", wav, "-l", "ru", "-t", "6",
                "-np", "-nt", "-otxt", "-of", output, "-nf"];
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            if (!gpu)
                start.ArgumentList.Add("-ng");

            timeout.Token.ThrowIfCancellationRequested();
            // Child processes inherit this setting. A DLL loader error must exit
            // the process so recognition can switch to the CPU without a dialog.
            SetErrorMode(GetErrorMode() | FailCriticalErrors);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Whisper не запустился.");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill();
                await process.WaitForExitAsync().ConfigureAwait(false);
                throw;
            }
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            if (process.ExitCode != 0 || !File.Exists(output + ".txt"))
                throw new InvalidOperationException($"Whisper завершился с кодом {process.ExitCode}.");
            string text = (await File.ReadAllTextAsync(output + ".txt", timeout.Token).ConfigureAwait(false)).Trim();
            return text.StartsWith('[') && text.EndsWith(']') ? string.Empty : text;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
