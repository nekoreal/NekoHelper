using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal sealed class InstantReplay
{
    private const int SegmentSeconds = 2;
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

    public void Trim()
    {
        foreach (string file in Completed().Skip(capacity / SegmentSeconds))
            File.Delete(file);
    }

    internal static int? ParseDuration(string argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
            return 0;
        var match = Regex.Match(CommandText.PhraseKey(argument),
            @"^(?:(?:за|последние|последний|последнюю) )*([\p{L}\d ]+?)(?: (секунд[уы]?|сек|минут[уы]?|мин))?$");
        if (!match.Success)
            return null;
        string amount = Regex.Replace(match.Groups[1].Value, @"\bдве\b", "два");
        int? value = int.TryParse(amount, out int numeric) ? numeric : MusicCommand.ReadPercent(amount);
        if (value is null or < 1 or > 600)
            return null;
        int seconds = match.Groups[2].Value.StartsWith("мин", StringComparison.Ordinal) ? value.Value * 60 : value.Value;
        return seconds <= 600 ? seconds : null;
    }

    public async Task<string> SaveAsync(int seconds, CancellationToken token)
    {
        seconds = seconds == 0 ? capacity : Math.Min(seconds, capacity);
        var files = Completed().Take((seconds + SegmentSeconds - 1) / SegmentSeconds).Reverse().ToArray();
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
            int offset = Math.Max(0, files.Length * SegmentSeconds - seconds);
            foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-n",
                "-f", "concat", "-safe", "1", "-i", list })
                start.ArgumentList.Add(arg);
            string[] encoding = offset == 0 ? ["-c", "copy"] :
                ["-ss", offset.ToString(CultureInfo.InvariantCulture), "-t", seconds.ToString(CultureInfo.InvariantCulture),
                 "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-b:a", $"{ScreenRecording.AudioKbps}k"];
            foreach (string arg in encoding)
                start.ArgumentList.Add(arg);
            start.ArgumentList.Add(temporary);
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
