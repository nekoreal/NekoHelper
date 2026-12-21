using System.Diagnostics;
using System.IO;

namespace NekoHelper.App;

internal static class ReplayFiles
{
    internal static string? FindLatest(string folder, string? renamed)
    {
        if (!Directory.Exists(folder))
            return null;
        var candidates = Directory.EnumerateFiles(folder, "Nika-Replay-*.mkv")
            .Where(path => !path.EndsWith(".partial.mkv", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(renamed) && renamed == Path.GetFileName(renamed) &&
            Path.GetExtension(renamed).Equals(".mkv", StringComparison.OrdinalIgnoreCase))
        {
            string path = Path.Combine(folder, renamed);
            if (File.Exists(path))
                candidates = candidates.Append(path);
        }
        return candidates.Select(path => new FileInfo(path)).Where(file => file.Exists && file.Length > 0)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()?.FullName;
    }

    internal static string Rename(string path, string name)
    {
        name = name.Trim();
        string extension = Path.GetExtension(path);
        if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            name = name[..^extension.Length].TrimEnd();
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Введите имя файла без недопустимых символов.");

        string destination = Path.Combine(Path.GetDirectoryName(path)!, name + extension);
        if (destination.Equals(path, StringComparison.Ordinal))
            return path;
        if (!destination.Equals(path, StringComparison.OrdinalIgnoreCase) && File.Exists(destination))
            throw new IOException("Файл с таким именем уже существует.");
        File.Move(path, destination);
        return destination;
    }

    internal static async Task PreparePreviewAsync(string path, string output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(ScreenRecording.ResolveTool())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-i", path,
                     "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy", "-movflags", "+faststart", output })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить FFmpeg.");
        var diagnostics = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await diagnostics.ConfigureAwait(false);
            throw;
        }
        string error = await diagnostics.ConfigureAwait(false);
        if (process.ExitCode != 0 || !File.Exists(output))
            throw new IOException("Не удалось подготовить видео. " + error.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
    }
}
