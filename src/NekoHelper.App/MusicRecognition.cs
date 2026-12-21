using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NAudio.Wave;

namespace NekoHelper.App;

internal sealed record RecognizedTrack(string Title, string Artist, string? Cover = null, string? LargeCover = null)
{
    public string SearchText => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} — {Title}";

    public string[] Artwork
    {
        get
        {
            string? preview = Https(Cover) ?? Https(LargeCover);
            if (preview is null)
                return [];
            string? original = Https(LargeCover);
            return [original is null || original == preview ? preview : $"{preview}\n{original}"];
        }
    }

    private static string? Https(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri.AbsoluteUri : null;
}

internal static class MusicRecognition
{
    internal const string Desktop = "Звук компьютера";
    internal const string Microphone = "Микрофон";

    internal static bool IsValidSource(string source) =>
        CommandText.PhraseKey(source) is "" or "звук компьютера" or "микрофон";

    internal static bool TryCommand(string text, out string source)
    {
        source = CommandText.PhraseKey(text) switch
        {
            "шазам" or "что за песня" or "распознай песню" or "шазам со звука компьютера" => Desktop,
            "шазам с микрофона" or "распознай песню с микрофона" => Microphone,
            _ => ""
        };
        return source.Length > 0;
    }

    internal static string? FindTool()
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "shazam", "recognize-music.exe");
        if (File.Exists(bundled))
            return bundled;
        if (LocalProject.Root is not { } root)
            return null;
        string local = Path.Combine(root, ".tools", "shazam", "recognize-music", "recognize-music.exe");
        return File.Exists(local) ? local : null;
    }

    internal static async Task<byte[]> CaptureAsync(int? microphone, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using IWaveIn capture = microphone is int device
            ? new WaveInEvent { DeviceNumber = device, WaveFormat = new WaveFormat(44100, 16, 1) }
            : new WasapiLoopbackCapture();
        using var audio = new MemoryStream();
        using var wave = new WaveFileWriter(audio, capture.WaveFormat);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        capture.DataAvailable += (_, e) => wave.Write(e.Buffer, 0, e.BytesRecorded);
        capture.RecordingStopped += (_, e) =>
        {
            if (e.Exception is { } error)
                stopped.TrySetException(error);
            else
                stopped.TrySetResult();
        };
        capture.StartRecording();
        try
        {
            await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(10), token), stopped.Task).ConfigureAwait(false);
        }
        finally
        {
            if (!stopped.Task.IsCompleted)
                capture.StopRecording();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        if (wave.Length < capture.WaveFormat.AverageBytesPerSecond)
            return [];
        wave.Flush();
        return audio.ToArray();
    }

    internal static async Task<RecognizedTrack?> RecognizeAsync(string tool, byte[] audio, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(22));
        var start = new ProcessStartInfo(tool)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить распознавание музыки.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(audio, timeout.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            string diagnostics = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                Debug.WriteLine(diagnostics);
                throw new IOException("Shazam недоступен. Проверь подключение к интернету и попробуй снова.");
            }
            return JsonSerializer.Deserialize<RecognizedTrack>(await output.ConfigureAwait(false));
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
    }
}
