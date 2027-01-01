using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal sealed class InstantReplay
{
    internal const int SegmentSeconds = 1;
    private readonly string folder;
    private readonly int capacity;
    public InstantReplay(int minutes)
    {
        capacity = Math.Clamp(minutes, 1, 10) * 60;
        folder = Directory.CreateTempSubdirectory("NekoHelper-Replay-").FullName;
    }

    public string Folder => folder;

    // The newest file is still open in FFmpeg. Keep only completed segments.
    private string[] Completed() => [.. Directory.EnumerateFiles(folder, "part-*.mkv")
        .OrderByDescending(file => file, StringComparer.Ordinal).Skip(1)];

    public bool HasCompletedSegment => Completed().Length > 0;

    public void Trim()
    {
        foreach (string file in Completed().Skip(capacity / SegmentSeconds))
            File.Delete(file);
    }

    internal static int? ParseDuration(string argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
            return 0;
        string amount = Regex.Replace(argument.Trim(), @"^(?:за\s+)?(?:последни[ейх]\s+|последнюю\s+)?",
            "", RegexOptions.IgnoreCase).TrimEnd('.', ',', '!', '?', '…').TrimEnd();
        int? seconds;
        var clock = Regex.Match(amount, @"^([0-9]{1,2}):([0-5][0-9])$");
        if (clock.Success)
            seconds = int.Parse(clock.Groups[1].Value) * 60 + int.Parse(clock.Groups[2].Value);
        else if (ReminderCommand.TryReadDuration(amount, out var duration, out string rest))
            seconds = rest.Length == 0 ? (int)Math.Ceiling(duration.TotalSeconds) : null;
        else
            seconds = SpokenNumber.Read(amount);
        return seconds is >= 1 and <= 600 ? seconds : null;
    }

    public async Task<string> SaveAsync(int seconds, CancellationToken token, bool waitForCurrentSegment = false)
    {
        if (waitForCurrentSegment)
        {
            string? lastCompleted = Completed().FirstOrDefault();
            long deadline = Environment.TickCount64 + (SegmentSeconds * 1000) + 500;
            while (Environment.TickCount64 < deadline)
            {
                await Task.Delay(100, token).ConfigureAwait(false);
                if (Completed().FirstOrDefault() != lastCompleted)
                    break;
            }
        }
        seconds = seconds == 0 ? capacity : Math.Min(seconds, capacity);
        var files = Completed().Take(seconds / SegmentSeconds).Reverse().ToArray();
        if (files.Length == 0)
            throw new InvalidOperationException("Повтор ещё набирается. Подожди несколько секунд.");

        string list = Path.Combine(folder, "export.ffconcat");
        Directory.CreateDirectory(ScreenRecording.Folder);
        string output = Path.Combine(ScreenRecording.Folder, $"Nika-Replay-{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}.mkv");
        string temporary = Path.ChangeExtension(output, ".partial.mkv");
        try
        {
            await File.WriteAllLinesAsync(list, files.Select(file => $"file '{Path.GetFileName(file)}'"), token).ConfigureAwait(false);
            var start = new ProcessStartInfo(ScreenRecording.ResolveTool())
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-xerror", "-nostdin", "-n",
                "-f", "concat", "-safe", "1", "-i", list, "-map", "0", "-c", "copy", temporary })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить FFmpeg.");
            var error = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill();
                await process.WaitForExitAsync().ConfigureAwait(false);
                throw;
            }
            string diagnostics = (await error.ConfigureAwait(false)).Trim();
            if (process.ExitCode != 0 || !File.Exists(temporary) || new FileInfo(temporary).Length == 0)
                throw new IOException($"Не удалось сохранить повтор. {diagnostics.Split('\n').FirstOrDefault()}");
            File.Move(temporary, output);
            return output;
        }
        finally
        {
            File.Delete(list);
            File.Delete(temporary);
        }
    }

    public void Cleanup()
    {
        foreach (string file in Directory.EnumerateFiles(folder))
            File.Delete(file);
        Directory.Delete(folder);
    }
}
