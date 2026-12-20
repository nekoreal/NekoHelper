using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal static class YouTubeMusicCatalog
{
    private const int MaxResults = 50;
    private const string AudioFormat = "bestaudio[ext=m4a][protocol=https]";
    private const string PreviewFormat = "worstaudio[acodec=opus][protocol=https]/worstaudio[ext=m4a][protocol=https]";

    public static async Task<CatalogTrack[]> SearchAsync(string query, CancellationToken token)
    {
        var queries = MusicTrackMatch.QueryVariants(query);
        if (queries.Length == 0)
            return [];
        var variants = await Task.WhenAll(queries.Select(async variant =>
        {
            try { return (Tracks: await SearchVariantAsync(variant, MaxResults / queries.Length, token), Error: (Exception?)null); }
            catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or OperationCanceledException && !token.IsCancellationRequested)
            {
                return (Tracks: Array.Empty<CatalogTrack>(), Error: error);
            }
        }));
        token.ThrowIfCancellationRequested();
        if (variants.All(attempt => attempt.Error is not null))
            throw variants[0].Error!;
        return MusicTrackMatch.RankOnline(variants.SelectMany(attempt => attempt.Tracks), query);
    }

    private static async Task<CatalogTrack[]> SearchVariantAsync(string query, int limit, CancellationToken token)
    {
        string hint = Regex.IsMatch(query, @"\p{IsCyrillic}") ? " музыка" : " music";
        using var json = new MemoryStream();
        await RunAsync(["--flat-playlist", "--dump-single-json", "--", $"ytsearch{limit}:{query}{hint}"],
            json, TimeSpan.FromSeconds(30), token);
        json.Position = 0;
        using var result = await JsonDocument.ParseAsync(json, cancellationToken: token);
        var entries = result.RootElement.GetProperty("entries").EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.Object).ToArray();
        var tracks = new List<CatalogTrack>();
        foreach (var item in entries)
        {
            string id = ReadText(item, "id");
            string title = ReadText(item, "title");
            if (!Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{11}\z") || title.Length == 0)
                continue;
            TimeSpan? duration = item.TryGetProperty("duration", out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetDouble(out double seconds) && seconds is > 0 and < 86400 ? TimeSpan.FromSeconds(seconds) : null;
            tracks.Add(new(title, ReadText(item, "uploader", "channel"), ".m4a", null,
                new Uri($"https://www.youtube.com/watch?v={id}"), duration));
        }
        return tracks.ToArray();
    }

    public static async Task<(Uri Address, long? Size)> ResolveStreamAsync(Uri source, CancellationToken token, bool alternate = false)
    {
        using var output = new MemoryStream();
        await RunAsync(["--no-playlist", "--format", alternate ? AudioFormat : PreviewFormat,
            "--print", "%(url)j", "--print", "%(filesize)j", "--", source.AbsoluteUri],
            output, TimeSpan.FromSeconds(30), token);
        string[] fields = Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? address = fields.Length > 0 ? JsonSerializer.Deserialize<string>(fields[0]) : null;
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? stream) || stream.Scheme != Uri.UriSchemeHttps)
            throw new IOException("YouTube не вернул аудиопоток.");
        return (stream, fields.Length > 1 && long.TryParse(fields[1], out long bytes) && bytes > 0 ? bytes : null);
    }

    public static async Task FetchAsync(Uri source, string destination, IProgress<double> progress, CancellationToken token)
    {
        await using var audio = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 81920, useAsync: true);
        await RunAsync(["--no-playlist", "--progress", "--newline", "--progress-delta", "0.2",
            "--progress-template", "download:NIKA_PROGRESS %(progress.downloaded_bytes)s %(progress.total_bytes,progress.total_bytes_estimate)s",
            "--max-filesize", "100M",
            "--format", AudioFormat, "--output", "-", "--", source.AbsoluteUri],
            audio, TimeSpan.FromMinutes(3), token, progress);
        if (audio.Length == 0)
            throw new IOException("YouTube не вернул аудио.");
    }

    private static string ReadText(JsonElement item, params string[] names)
    {
        foreach (string name in names)
            if (item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "";
        return "";
    }

    private static async Task RunAsync(string[] arguments, Stream output, TimeSpan limit, CancellationToken token,
        IProgress<double>? progress = null)
    {
        string tools = Path.Combine(AppContext.BaseDirectory, "music-tools");
        string executable = Path.Combine(tools, "yt-dlp.exe");
        if (!File.Exists(executable))
            throw new FileNotFoundException("Для поиска на YouTube установи музыкальный модуль через scripts/install-music-tools.ps1.");

        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = tools,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("--ignore-config");
        start.ArgumentList.Add("--no-plugin-dirs");
        start.ArgumentList.Add("--no-cache-dir");
        string deno = Path.Combine(tools, "deno.exe");
        string node = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
        if (File.Exists(deno) || File.Exists(node))
        {
            start.ArgumentList.Add("--no-js-runtimes");
            start.ArgumentList.Add("--js-runtimes");
            start.ArgumentList.Add(File.Exists(deno) ? $"deno:{deno}" : $"node:{node}");
        }
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["PYTHONIOENCODING"] = "utf-8";

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(limit);
        using var process = new Process { StartInfo = start };
        token.ThrowIfCancellationRequested();
        try { process.Start(); }
        catch (Win32Exception error) { throw new IOException("Не удалось запустить yt-dlp.", error); }

        Task readErrors = progress is null
            ? process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token)
            : ReadProgressAsync(process.StandardError, progress, timeout.Token);
        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
            await readErrors;
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0)
                throw new IOException("YouTube не вернул результат. Проверь подключение или обнови yt-dlp.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        }
    }

    private static async Task ReadProgressAsync(StreamReader input, IProgress<double> progress, CancellationToken token)
    {
        while (await input.ReadLineAsync(token) is { } line)
        {
            if (!line.StartsWith("NIKA_PROGRESS ", StringComparison.Ordinal))
                continue;
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 3 &&
                long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out long received) &&
                long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out long total) && total > 0)
                progress.Report(received * 100.0 / total);
        }
    }
}
