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
        new("720p", 720, 3000),
        new("1080p", 1080, 6000),
        new("1440p", 1440, 12000)
    ];
}

internal sealed record RecordingCodec(string Label, string Encoder, string[] Options)
{
    public static readonly RecordingCodec[] All =
    [
        new("H.264 · процессор", "libx264", ["-preset", "ultrafast"]),
        new("H.264 · NVIDIA NVENC", "h264_nvenc", ["-preset", "p2", "-tune", "ll", "-rc-lookahead", "0"]),
        new("H.265 (HEVC) · процессор", "libx265",
            ["-preset", "ultrafast", "-x265-params", "open-gop=0:log-level=error"]),
        new("AV1 · процессор", "libaom-av1",
            ["-usage", "realtime", "-cpu-used", "8", "-row-mt", "1"]),
    ];

    public string[] Arguments => ["-c:v", Encoder, .. Options, "-pix_fmt", "yuv420p"];
}

internal sealed record RecordingMix(int Microphone = 100, int Applications = 100,
    IReadOnlyDictionary<string, int>? ApplicationLevels = null)
{
    public static int Clamp(int percent) => Math.Clamp(percent, 0, 200);
    private static double Gain(int percent) => Clamp(percent) / 100.0;
    public float AppGain(string name) => (float)Gain(ApplicationLevels?.GetValueOrDefault(name, 100) ?? 100);

    public string[] AudioArguments(bool microphone, bool apps, bool separateAudioTracks)
    {
        const string limiter = "alimiter=limit=0.95:level=0:latency=1";
        var tracks = new List<string>();
        var filters = new List<string>();
        if (microphone)
        {
            tracks.Add("Микрофон");
            filters.Add(FormattableString.Invariant($"[1:a]volume={Gain(Microphone)}[mic]"));
        }
        if (apps)
        {
            tracks.AddRange(["Игра / выбранное окно", "Discord", "Другие приложения"]);
            int appInput = microphone ? 2 : 1;
            filters.Add(FormattableString.Invariant($"[{appInput}:a]volume={Gain(Applications)},asplit=3[app0][app1][app2]"));
            for (int index = 0; index < ProcessRecordingAudio.TrackCount; index++)
                filters.Add($"[app{index}]pan=stereo|c0=c{index * 2}|c1=c{index * 2 + 1}[source{index}]");
        }
        string[] labels = [.. (microphone ? new[] { "mic" } : []),
            .. (apps ? new[] { "source0", "source1", "source2" } : [])];
        if (labels.Length == 0)
            return [];
        if (separateAudioTracks)
        {
            for (int index = 0; index < labels.Length; index++)
            {
                filters.Add($"[{labels[index]}]asplit=2[m{index}][s{index}];[s{index}]{limiter}[track{index}]");
                labels[index] = $"m{index}";
            }
        }
        string mixInputs = string.Concat(labels.Select(label => $"[{label}]"));
        string combine = labels.Length == 1 ? "" : $"amix=inputs={labels.Length}:normalize=0,";
        filters.Add($"{mixInputs}{combine}{limiter}[mix]");
        var args = new List<string> { "-filter_complex", string.Join(';', filters), "-map", "[mix]",
            "-metadata:s:a:0", "title=Общий звук", "-disposition:a:0", "default",
            "-c:a", "aac", "-b:a", FormattableString.Invariant($"{ScreenRecording.AudioKbps}k") };
        for (int index = 0; separateAudioTracks && index < tracks.Count; index++)
            args.AddRange(["-map", $"[track{index}]", $"-metadata:s:a:{index + 1}", $"title={tracks[index]}",
                $"-disposition:a:{index + 1}", "0"]);
        return args.ToArray();
    }
}

internal sealed class ScreenRecording : IDisposable
{
    internal const int AudioKbps = 160;
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        "NekoHelper");

    private readonly Process process;
    private readonly Task<string> errors;
    private readonly Task progress;
    private readonly object markerGate = new();
    private readonly List<RecordingMarker> markers = [];
    private long sampledAt = Stopwatch.GetTimestamp();
    private TimeSpan sampledPosition;
    private readonly Task<string?> completion;
    private readonly ProcessRecordingAudio? applicationAudio;
    public string FilePath { get; }

    private ScreenRecording(Process process, string filePath, ProcessRecordingAudio? applicationAudio, bool segmented)
    {
        this.process = process;
        this.applicationAudio = applicationAudio;
        FilePath = filePath;
        errors = process.StandardError.ReadToEndAsync();
        progress = segmented ? Task.CompletedTask : ReadProgressAsync();
        completion = FinishAsync(segmented);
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

    internal static string ResolveTool()
    {
        string tool = Path.Combine(AppContext.BaseDirectory, "recording-tools", "ffmpeg.exe");
        if (!File.Exists(tool) && LocalProject.Root is { } root)
            tool = Path.Combine(root, ".tools", "recording-tools", "ffmpeg.exe");
        if (!File.Exists(tool))
            throw new FileNotFoundException("Помести ffmpeg.exe в папку recording-tools рядом с NekoHelper.App.exe.");
        return tool;
    }

    public static ScreenRecording Start(RecordingSource source, RecordingPreset preset, RecordingCodec codec, string? microphone,
        RecordingAppSelection selection, string? replayFolder = null, RecordingMix? mix = null,
        bool captureCursor = false, int framesPerSecond = 30, bool separateAudioTracks = true)
    {
        mix ??= new RecordingMix();
        string tool = ResolveTool();
        if (source.Window != 0 && (GetWindowThreadProcessId(source.Window, out uint owner) == 0 ||
            owner != source.ProcessId || IsIconic(source.Window)))
            throw new InvalidOperationException("Окно закрыто или свёрнуто. Разверни его и обнови список.");

        Directory.CreateDirectory(Folder);
        string file = replayFolder is null ? Path.Combine(Folder, $"Nika-{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}.mkv")
            : Path.Combine(replayFolder, "part-%08d.mkv");
        string destination = replayFolder is null ? Path.ChangeExtension(file, ".partial.mkv") : file;
        var start = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = replayFolder is null,
            RedirectStandardError = true
        };
        Add("-hide_banner", "-loglevel", "error", "-n", "-f", "gdigrab", "-framerate", framesPerSecond.ToString(CultureInfo.InvariantCulture),
            "-draw_mouse", captureCursor ? "1" : "0");
        if (replayFolder is null)
            Add("-progress", "pipe:1", "-stats_period", "0.25");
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
        if (microphone is not null)
            Add("-f", "dshow", "-audio_buffer_size", "100", "-i", $"audio={microphone}");
        var appAudio = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) &&
            (selection.EnabledByDefault || selection.OverrideCount > 0)
            ? new ProcessRecordingAudio(() => RecordingApplication.Find(audioSessionsOnly: true)
                .Where(app => selection.Includes(app.Name)).SelectMany(app => app.ProcessIds.Select(id => (id, app.Name)))
                .DistinctBy(process => process.id).ToDictionary(process => process.id, process => new ProcessRecordingAudio.Source(process.Name, mix.AppGain(process.Name),
                    TrackFor(process.id, process.Name, source.ProcessId))))
            : null;
        if (appAudio is not null)
        {
            Add("-f", "f32le",
                "-ar", ProcessRecordingAudio.SampleRate.ToString(CultureInfo.InvariantCulture),
                "-ac", (ProcessRecordingAudio.Channels * ProcessRecordingAudio.TrackCount).ToString(CultureInfo.InvariantCulture),
                "-probesize", "32", "-analyzeduration", "1", "-i", appAudio.Path);
        }
        Add("-map", "0:v");
        Add(mix.AudioArguments(microphone is not null, appAudio is not null, separateAudioTracks));
        string bitrate = FormattableString.Invariant($"{preset.VideoKbps}k");
        Add("-vf", FormattableString.Invariant($"scale=-2:trunc(min(ih\\,{preset.Height})/2)*2"));
        Add(codec.Arguments);
        Add("-b:v", bitrate, "-maxrate", bitrate, "-bufsize", bitrate);
        if (replayFolder is not null)
        {
            string seconds = InstantReplay.SegmentSeconds.ToString(CultureInfo.InvariantCulture);
            Add("-g", (framesPerSecond * InstantReplay.SegmentSeconds).ToString(CultureInfo.InvariantCulture),
                "-force_key_frames", $"expr:gte(t,n_forced*{seconds})", "-f", "segment",
                "-segment_time", seconds, "-reset_timestamps", "1");
        }
        Add(destination);
        try
        {
            return new ScreenRecording(Process.Start(start) ??
                throw new InvalidOperationException("Не удалось запустить FFmpeg."), file, appAudio, replayFolder is not null);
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

    private static int TrackFor(int pid, string name, uint windowProcess)
    {
        if (name.Equals("Discord", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("DiscordCanary", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("DiscordPTB", StringComparison.OrdinalIgnoreCase))
            return 1;
        if ((uint)pid == windowProcess)
            return 0;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.MainModule?.FileName.Contains(
                @"\steamapps\common\", StringComparison.OrdinalIgnoreCase) == true)
                return 0;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception or NotSupportedException) { }
        return 2;
    }

    public Task<string?> WaitAsync() => completion;

    internal RecordingMarker? AddMarker(string label)
    {
        lock (markerGate)
        {
            if (process.HasExited)
                return null;
            TimeSpan position = sampledPosition + Stopwatch.GetElapsedTime(sampledAt);
            if (markers.LastOrDefault() is { } previous && position < previous.Position)
                position = previous.Position;
            var marker = new RecordingMarker(position, label.Length == 0 ? $"Метка {markers.Count + 1}" : label);
            markers.Add(marker);
            return marker;
        }
    }

    private async Task ReadProgressAsync()
    {
        const string prefix = "out_time_us=";
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal) ||
                !long.TryParse(line.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long microseconds) ||
                microseconds > long.MaxValue / 10)
                continue;
            lock (markerGate)
            {
                sampledPosition = TimeSpan.FromTicks(microseconds * 10);
                sampledAt = Stopwatch.GetTimestamp();
            }
        }
    }

    private async Task<string?> FinishAsync(bool segmented)
    {
        await process.WaitForExitAsync().ConfigureAwait(false);
        string error = (await errors.ConfigureAwait(false)).Trim();
        await progress.ConfigureAwait(false);
        string? audioError = null;
        if (applicationAudio is { } audio)
        {
            audio.Stop();
            try { await audio.Completion.ConfigureAwait(false); }
            catch (Exception ex) when (ex is COMException or TimeoutException or IOException)
            {
                audioError = $"Звук приложений: {ex.Message}";
            }
        }
        audioError ??= applicationAudio?.Warning;
        if (segmented)
            return process.ExitCode == 0 ? audioError : Failure();

        string temporary = Path.ChangeExtension(FilePath, ".partial.mkv");
        if (!File.Exists(temporary))
            return Failure();
        if (new FileInfo(temporary).Length == 0)
        {
            File.Delete(temporary);
            return Failure();
        }
        if (process.ExitCode != 0)
            return $"{Failure()} В папке записей остался незавершённый файл «{Path.GetFileName(temporary)}».";

        File.Move(temporary, FilePath);
        try
        {
            RecordingMarker[] savedMarkers;
            lock (markerGate)
            {
                savedMarkers = markers.Select(marker => sampledPosition > TimeSpan.Zero && marker.Position > sampledPosition
                    ? marker with { Position = sampledPosition } : marker).ToArray();
            }
            if (savedMarkers.Length > 0)
                RecordingMarker.Save(FilePath, savedMarkers);
        }
        catch (Exception errorSavingMarkers) when (errorSavingMarkers is IOException or UnauthorizedAccessException)
        {
            return audioError is null ? "Видео сохранено. Не удалось сохранить метки." :
                audioError + " Не удалось сохранить метки.";
        }
        return audioError;

        string Failure() => error.Length > 0 ? error.Split('\n')[0].Trim()
            : audioError ?? "Запись завершилась без видео.";
    }

    public bool WasStopRequested { get; private set; }
    public bool ExitedWithError => process.ExitCode != 0;

    public async Task StopAsync()
    {
        WasStopRequested = true;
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
