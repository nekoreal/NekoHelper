using System.IO;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal sealed record CatalogTrack(string Title, string Artist, string Extension, Uri? Audio, Uri Source, TimeSpan? Duration = null)
{
    public string Provider => Audio is null ? "YouTube" : "Internet Archive";
    public string Credit => Artist.Length == 0 ? Provider : $"{Artist} · {Provider}";
    public string Location => Source.AbsoluteUri;
    public string DurationLabel => Duration is { } length ? FormatTime(length) : "";
    internal static string FormatTime(TimeSpan time) => time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
}

internal static class MusicCatalog
{
    public const int PageSize = 5;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    public static async Task<(CatalogTrack[] Tracks, bool HasMore)> SearchAsync(string text, int page, CancellationToken token)
    {
        string words = string.Join(' ', Regex.Matches(text, @"[\p{L}\p{M}\p{N}]+").Select(match => match.Value));
        if (words.Length < 2)
            return ([], false);

        string query = $"mediatype:audio AND licenseurl:http*creativecommons.org* AND (title:\"{words}\"^5 OR creator:\"{words}\"^3 OR description:\"{words}\")";
        string url = $"https://archive.org/advancedsearch.php?q={Uri.EscapeDataString(query)}&fl%5B%5D=identifier&rows={PageSize}&page={page}&output=json";
        using var results = await ReadJsonAsync(url, token);
        if (!results.RootElement.TryGetProperty("response", out JsonElement response))
            throw new IOException("Каталог не вернул результаты.");
        var tracks = await Task.WhenAll(response.GetProperty("docs").EnumerateArray()
            .Select(item => ReadTrackAsync(ReadText(item, "identifier"), words, token)));
        return (tracks.OfType<CatalogTrack>().ToArray(), response.GetProperty("numFound").GetInt32() > page * PageSize);
    }

    private static async Task<CatalogTrack?> ReadTrackAsync(string identifier, string words, CancellationToken token)
    {
        if (identifier.Length == 0)
            return null;
        string id = Uri.EscapeDataString(identifier);
        using var details = await ReadJsonAsync($"https://archive.org/metadata/{id}", token);
        JsonElement root = details.RootElement;
        if (!root.TryGetProperty("metadata", out JsonElement metadata) ||
            !root.TryGetProperty("files", out JsonElement files) ||
            !Uri.TryCreate(ReadText(metadata, "licenseurl"), UriKind.Absolute, out Uri? license) ||
            !license.Host.Equals("creativecommons.org", StringComparison.OrdinalIgnoreCase) ||
            !(license.AbsolutePath.StartsWith("/licenses/", StringComparison.Ordinal) ||
              license.AbsolutePath.StartsWith("/publicdomain/", StringComparison.Ordinal)))
            return null;

        string title = ReadText(metadata, "title");
        var file = files.EnumerateArray()
            .Where(item => ReadText(item, "private") != "true")
            .Select(item => (Name: ReadText(item, "name"), Title: ReadText(item, "title"), Length: ReadText(item, "length")))
            .Where(item => Path.GetExtension(item.Name).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => (item.Title + " " + item.Name).Contains(words, StringComparison.OrdinalIgnoreCase))
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (file.Name is null)
            return null;
        string name = file.Title.Length > 0 ? file.Title : title.Length > 0 ? title : Path.GetFileNameWithoutExtension(file.Name);
        string encodedFile = string.Join('/', file.Name.Split('/').Select(Uri.EscapeDataString));
        TimeSpan? duration = double.TryParse(file.Length, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
            seconds is > 0 and < 86400 ? TimeSpan.FromSeconds(seconds) : null;
        return new(name, ReadText(metadata, "creator"), ".mp3", new($"https://archive.org/download/{id}/{encodedFile}"),
            new($"https://archive.org/details/{id}"), duration);
    }

    private static async Task<JsonDocument> ReadJsonAsync(string url, CancellationToken token)
    {
        using var response = await Http.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
    }

    private static string ReadText(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out JsonElement value))
            return "";
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0)
            value = value[0];
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
    }

    public static async Task FetchAsync(CatalogTrack track, string destination, IProgress<double> progress, CancellationToken token)
    {
        if (track.Audio is null)
        {
            await YouTubeMusicCatalog.FetchAsync(track.Source, destination, progress, token);
            return;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var response = await Http.GetAsync(track.Audio, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType is "text/html" or "application/json")
            throw new IOException("Каталог не вернул аудиофайл.");
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 81920, useAsync: true);
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        byte[] buffer = new byte[81920];
        long downloaded = 0;
        int lastPercent = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, timeout.Token)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
            downloaded += count;
            if (response.Content.Headers.ContentLength is > 0 and var total)
            {
                int percent = (int)Math.Min(100, 100.0 * downloaded / total);
                if (percent != lastPercent)
                    progress.Report(lastPercent = percent);
            }
        }
        if (downloaded == 0)
            throw new IOException("Каталог не вернул аудио.");
    }
}
