using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace NekoHelper.App;

internal sealed record RecordingSource(string Label, string Id, Rectangle Bounds, nint Window = default,
    uint ProcessId = 0)
{
    public static RecordingSource[] Available()
    {
        var screens = Screen.AllScreens.Select((screen, index) => new RecordingSource(
            $"Монитор {index + 1} · {screen.Bounds.Width} × {screen.Bounds.Height}",
            screen.DeviceName, screen.Bounds)).ToArray();
        var windows = new List<RecordingSource>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.MainWindowHandle == 0 ||
                        string.IsNullOrWhiteSpace(process.MainWindowTitle))
                        continue;
                    var window = process.MainWindowHandle;
                    windows.Add(new RecordingSource(process.MainWindowTitle,
                        window.ToString(CultureInfo.InvariantCulture), Rectangle.Empty, window, (uint)process.Id));
                }
                catch (InvalidOperationException) { }
            }
        }
        return [.. screens, .. windows.OrderBy(window => window.Label, StringComparer.CurrentCultureIgnoreCase)];
    }
}

internal sealed record RecordingPreset(string Label, int Height, int VideoKbps)
{
    public static readonly RecordingPreset[] All =
    [
        new("720p · 30 кадров/с", 720, 3000),
        new("1080p · 30 кадров/с", 1080, 6000),
        new("1440p · 30 кадров/с", 1440, 12000)
    ];
}

internal sealed class ScreenRecording : IDisposable
{
    internal const int AudioKbps = 160;
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        "NekoHelper");

    private readonly Process process;
    private readonly Task<string> errors;
    private readonly ProcessRecordingAudio? applicationAudio;
    public string FilePath { get; }

    private ScreenRecording(Process process, string filePath, ProcessRecordingAudio? applicationAudio)
    {
        this.process = process;
        this.applicationAudio = applicationAudio;
        FilePath = filePath;
        errors = process.StandardError.ReadToEndAsync();
    }

    internal static async Task<RecordingAudioInput[]> FindAudioInputsAsync()
    {
        var start = new ProcessStartInfo(ResolveTool())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (string arg in new[] { "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить FFmpeg.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string output;
        try { output = await process.StandardError.ReadToEndAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill();
            throw new IOException("FFmpeg не успел получить список аудиовходов.");
        }
        await process.WaitForExitAsync().ConfigureAwait(false);
        return Regex.Matches(output, """(?m)^.*?"([^"\r\n]+)" \(audio\)[ \t]*\r?\n[^\r\n]+?Alternative name "([^"\r\n]+)(?=")""")
            .Select(match => new RecordingAudioInput(match.Groups[1].Value, match.Groups[2].Value))
            .ToArray();
    }

    private static string ResolveTool()
    {
        string tool = Path.Combine(AppContext.BaseDirectory, "recording-tools", "ffmpeg.exe");
        if (!File.Exists(tool) && LocalProject.Root is { } root)
            tool = Path.Combine(root, ".tools", "recording-tools", "ffmpeg.exe");
        if (!File.Exists(tool))
            throw new FileNotFoundException("Помести ffmpeg.exe в папку recording-tools рядом с NekoHelper.App.exe.");
        return tool;
    }

    public static ScreenRecording Start(RecordingSource source, RecordingPreset preset, string? microphone,
        RecordingAppSelection selection)
    {
        string tool = ResolveTool();
        if (source.Window != 0 && (GetWindowThreadProcessId(source.Window, out uint owner) == 0 ||
            owner != source.ProcessId || IsIconic(source.Window)))
            throw new InvalidOperationException("Окно закрыто или свёрнуто. Разверни его и обнови список.");

        Directory.CreateDirectory(Folder);
        string file = Path.Combine(Folder, $"Nika-{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}.mkv");
        var start = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true
        };
        Add("-hide_banner", "-loglevel", "error", "-n", "-f", "gdigrab", "-framerate", "30");
        if (source.Window == 0)
        {
            Add("-offset_x", source.Bounds.X.ToString(CultureInfo.InvariantCulture),
                "-offset_y", source.Bounds.Y.ToString(CultureInfo.InvariantCulture),
                "-video_size", FormattableString.Invariant($"{source.Bounds.Width}x{source.Bounds.Height}"),
                "-i", "desktop");
        }
        else
        {
            Add("-i", $"hwnd={source.Id}");
        }
        int audioCount = microphone is null ? 0 : 1;
        if (microphone is not null)
            Add("-f", "dshow", "-audio_buffer_size", "100", "-i", $"audio={microphone}");
        var appAudio = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) &&
            (selection.EnabledByDefault || selection.OverrideCount > 0)
            ? new ProcessRecordingAudio(() => RecordingApplication.Find(audioSessionsOnly: true)
                .Where(app => selection.Includes(app.Name)).SelectMany(app => app.ProcessIds).Distinct().ToArray())
            : null;
        if (appAudio is not null)
        {
            Add("-f", "s16le",
                "-ar", ProcessRecordingAudio.SampleRate.ToString(CultureInfo.InvariantCulture),
                "-ac", ProcessRecordingAudio.Channels.ToString(CultureInfo.InvariantCulture),
                "-probesize", "32", "-analyzeduration", "1", "-i", appAudio.Path);
            audioCount++;
        }
        Add("-map", "0:v");
        if (audioCount == 1)
            Add("-map", "1:a");
        else if (audioCount == 2)
            Add("-filter_complex", "[1:a][2:a]amix=inputs=2:dropout_transition=0:normalize=1[mix]", "-map", "[mix]");
        if (audioCount > 0)
            Add("-c:a", "aac", "-b:a", FormattableString.Invariant($"{AudioKbps}k"));
        string bitrate = FormattableString.Invariant($"{preset.VideoKbps}k");
        Add("-vf", FormattableString.Invariant($"scale=-2:trunc(min(ih\\,{preset.Height})/2)*2"),
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
            "-b:v", bitrate, "-maxrate", bitrate, "-bufsize", bitrate, file);
        try
        {
            return new ScreenRecording(Process.Start(start) ??
                throw new InvalidOperationException("Не удалось запустить FFmpeg."), file, appAudio);
        }
        catch
        {
            if (appAudio is not null)
            {
                appAudio.Stop();
                try { appAudio.Completion.GetAwaiter().GetResult(); }
                finally { appAudio.Dispose(); }
            }
            throw;
        }

        void Add(params string[] arguments)
        {
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
        }
    }

    public async Task<string?> WaitAsync()
    {
        await process.WaitForExitAsync().ConfigureAwait(false);
        string error = (await errors.ConfigureAwait(false)).Trim();
        if (applicationAudio is { } audio)
        {
            audio.Stop();
            try { await audio.Completion.ConfigureAwait(false); }
            catch (Exception ex) when (ex is COMException or TimeoutException or IOException)
            {
                return $"Звук приложений: {ex.Message}";
            }
        }
        if (process.ExitCode == 0 && File.Exists(FilePath) && new FileInfo(FilePath).Length > 0)
            return null;
        return error.Length > 0 ? error.Split('\n')[0].Trim() : "Запись завершилась без видео.";
    }

    public async Task StopAsync()
    {
        if (process.HasExited)
            return;
        try
        {
            await process.StandardInput.WriteLineAsync("q").ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        catch (IOException) { }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        applicationAudio?.Dispose();
        process.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);
}

internal sealed record RecordingAudioInput(string Label, string? Id);
