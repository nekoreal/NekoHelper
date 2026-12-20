using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace NekoHelper.App;

// A private loopback URL lets the player request byte ranges without exposing
// the upstream URL to the WebView or waiting for a complete download.
internal sealed class PreviewAudioStream : IDisposable
{
    private const int ChunkSize = 256 * 1024;
    private static readonly HttpClient Http = new();
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource lifetime = new();
    private readonly string path = $"/{Guid.NewGuid():N}";
    private readonly Uri source;
    private readonly byte[] page;
    private readonly long? sourceSize;
    private volatile bool useSequentialStream;
    private volatile bool useQueryRange;
    public Uri Address { get; }
    public bool SupportsSeeking => !useSequentialStream;

    public PreviewAudioStream(Uri source, string playerPage, long? sourceSize = null)
    {
        this.source = source;
        this.sourceSize = sourceSize;
        page = Encoding.UTF8.GetBytes(playerPage);
        listener.Start();
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{path}/player");
        _ = AcceptAsync(lifetime.Token);
    }

    private async Task AcceptAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token);
                _ = RespondAsync(client, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SocketException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
    }

    private async Task RespondAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                headerTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                var wire = client.GetStream();
                using var reader = new StreamReader(wire, Encoding.ASCII, leaveOpen: true);
                string[] first = (await reader.ReadLineAsync(headerTimeout.Token) ?? "").Split(' ');
                if (first.Length != 3 || (first[1] != path + "/player" && first[1] != path + "/audio") ||
                    first[0] is not ("GET" or "HEAD"))
                {
                    await WriteAsync(wire, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", token);
                    return;
                }
                using var request = new HttpRequestMessage(new HttpMethod(first[0]), source);
                while (await reader.ReadLineAsync(headerTimeout.Token) is { Length: > 0 } line)
                    if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase) &&
                        RangeHeaderValue.TryParse(line[6..].Trim(), out var range) && range.Ranges.Count == 1)
                        request.Headers.Range = range;

                if (first[1] == path + "/player")
                {
                    await WriteAsync(wire, $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {page.Length}\r\nConnection: close\r\n\r\n", token);
                    if (request.Method == HttpMethod.Get)
                        await wire.WriteAsync(page, token);
                    return;
                }
                if (source.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
                {
                    if (!useSequentialStream && await TryRespondInChunksAsync(wire, request, token))
                        return;
                    // Some CDN edges serve the public audio as a normal streaming
                    // response but reject the Range header even for small requests.
                    request.Headers.Range = null;
                }
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                var headers = response.Content.Headers;
                var output = new StringBuilder($"HTTP/1.1 {(int)response.StatusCode} {response.ReasonPhrase}\r\nConnection: close\r\n");
                if (!useSequentialStream && response.Headers.AcceptRanges.Count > 0)
                    output.Append($"Accept-Ranges: {string.Join(", ", response.Headers.AcceptRanges)}\r\n");
                if (headers.ContentType is { } type)
                    output.Append($"Content-Type: {type}\r\n");
                if (headers.ContentLength is { } length)
                    output.Append($"Content-Length: {length}\r\n");
                if (headers.ContentRange is { } contentRange)
                    output.Append($"Content-Range: {contentRange}\r\n");
                await WriteAsync(wire, output.Append("\r\n").ToString(), token);
                if (request.Method != HttpMethod.Head)
                    await response.Content.CopyToAsync(wire, token);
            }
            catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException or SocketException) { }
        }
    }

    private async Task<bool> TryRespondInChunksAsync(NetworkStream wire, HttpRequestMessage request, CancellationToken token)
    {
        var range = request.Headers.Range?.Ranges.FirstOrDefault();
        long start = range?.From ?? 0;
        long probeEnd = start + Math.Min(ChunkSize - 1L, long.MaxValue - start);
        if (range?.From is not null && range.To is long requestedEnd)
            probeEnd = Math.Min(probeEnd, requestedEnd);
        using var first = await ReadChunkAsync(start, probeEnd, token);
        if (first.StatusCode == HttpStatusCode.Forbidden || first.StatusCode == HttpStatusCode.OK)
        {
            useSequentialStream = true;
            return false;
        }
        if (first.Content.Headers.ContentRange?.Length is not long length)
        {
            int status = first.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable ? 416 : 502;
            await WriteAsync(wire, $"HTTP/1.1 {status} Upstream response\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", token);
            return true;
        }

        bool suffix = range is { From: null, To: not null };
        if (suffix)
            start = Math.Max(0, length - range!.To!.Value);
        long end = suffix ? length - 1 : Math.Min(range?.To ?? length - 1, length - 1);
        if (start > end)
        {
            await WriteAsync(wire, $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{length}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", token);
            return true;
        }

        string statusLine = range is null ? "200 OK" : "206 Partial Content";
        string contentRange = range is null ? "" : $"Content-Range: bytes {start}-{end}/{length}\r\n";
        await WriteAsync(wire, $"HTTP/1.1 {statusLine}\r\nAccept-Ranges: bytes\r\n{contentRange}" +
            $"Content-Type: {first.Content.Headers.ContentType}\r\nContent-Length: {end - start + 1}\r\nConnection: close\r\n\r\n", token);
        if (request.Method == HttpMethod.Head)
            return true;

        if (first.Content.Headers.ContentRange!.From == start && first.Content.Headers.ContentRange.To <= end)
            start = await CopyChunkAsync(first, wire, start, end, token);
        else
            first.Dispose();
        while (start <= end)
        {
            using var chunk = await ReadChunkAsync(start, Math.Min(start + ChunkSize - 1, end), token);
            start = await CopyChunkAsync(chunk, wire, start, end, token);
        }
        return true;
    }

    private async Task<HttpResponseMessage> ReadChunkAsync(long start, long end, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await FetchChunkAsync(start, end, token);
            }
            catch (Exception error) when (attempt < 2 && error is IOException or HttpRequestException)
            {
                await Task.Delay(200 * (attempt + 1), token);
            }
        }
    }

    private async Task<HttpResponseMessage> FetchChunkAsync(long start, long end, CancellationToken token)
    {
        if (useQueryRange && sourceSize is long queryLength && start < queryLength)
            return await ReadQueryRangeAsync(start, end, queryLength, token);
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        request.Headers.Range = new RangeHeaderValue(start, end);
        var result = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (result.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.OK && sourceSize is long length && start < length)
        {
            result.Dispose();
            var queryResult = await ReadQueryRangeAsync(start, end, length, token);
            useQueryRange = queryResult.StatusCode == HttpStatusCode.PartialContent;
            return queryResult;
        }
        return await BufferChunkAsync(result, token);
    }

    private async Task<HttpResponseMessage> ReadQueryRangeAsync(long start, long end, long length, CancellationToken token)
    {
        end = Math.Min(end, length - 1);
        var address = new UriBuilder(source);
        string query = address.Query.TrimStart('?');
        address.Query = $"{query}&range={start}-{end}";
        var result = await Http.GetAsync(address.Uri, HttpCompletionOption.ResponseHeadersRead, token);
        if (result.StatusCode == HttpStatusCode.OK && result.Content.Headers.ContentLength == end - start + 1 &&
            result.Content.Headers.ContentType?.MediaType is { } type && type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
        {
            result.StatusCode = HttpStatusCode.PartialContent;
            result.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, length);
        }
        return await BufferChunkAsync(result, token);
    }

    private static async Task<HttpResponseMessage> BufferChunkAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
            (int)response.StatusCode >= 500)
        {
            var status = response.StatusCode;
            response.Dispose();
            throw new HttpRequestException("Temporary failure reading audio.", null, status);
        }
        if (response.StatusCode != HttpStatusCode.PartialContent)
            return response;
        try
        {
            await response.Content.LoadIntoBufferAsync(ChunkSize, token);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static async Task<long> CopyChunkAsync(HttpResponseMessage response, Stream destination, long start, long end, CancellationToken token)
    {
        var range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range?.From != start ||
            range.To is not long last || last < start || last > end || response.Content.Headers.ContentLength != last - start + 1)
            throw new IOException("Unexpected audio byte range.");
        await response.Content.CopyToAsync(destination, token);
        return last + 1;
    }

    private static ValueTask WriteAsync(NetworkStream stream, string text, CancellationToken token) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(text), token);

    public void Dispose()
    {
        lifetime.Cancel();
        listener.Stop();
        lifetime.Dispose();
    }
}
