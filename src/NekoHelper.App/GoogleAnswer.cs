using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace NekoHelper.App;

internal sealed record GoogleOverview(string Text, string[] Images, Uri? Source);

internal static class GoogleAnswer
{
    private sealed record OverviewContent(string Text, string? Source);

    public static async Task<GoogleOverview?> FindAsync(Uri address, CoreWebView2Environment environment, CancellationToken token)
    {
        using var browser = new WebView2CompositionControl();
        var host = new Window
        {
            Content = browser, Width = 1000, Height = 700, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0
        };
        try
        {
            host.Show();
            await browser.EnsureCoreWebView2Async(environment).WaitAsync(token);
            browser.Source = address;
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(500, token);
                if (browser.Source?.Host is not ("www.google.com" or "google.com"))
                    continue;
                string json = await browser.ExecuteScriptAsync("""
                    (() => {
                      const label = /^(AI Overview|Обзор от ИИ|Обзор (?:на основе|с помощью) ИИ|Краткий обзор(?: от ИИ)?|Ответ ИИ)$/i;
                      const accessibleName = e => (e.getAttribute('aria-label') || e.textContent).replace(/\s+/g, ' ').trim();
                      const title = [...document.querySelectorAll('h1,h2,h3,[role="heading"],[aria-label],#search span,#rso span')]
                        .find(e => label.test(accessibleName(e)));
                      if (!title) return null;
                      const region = title.closest('section,[role="region"],[data-attrid*="ai_overview"]');
                      for (let box = region || title.parentElement, depth = 0; box && depth < 6; box = box.parentElement, depth++) {
                        if (/^(search|main|rso|center_col)$/.test(box.id) ||
                            box.matches('body,main,[role="main"]') || box.querySelector('h3 a,a h3')) break;
                        const content = box.cloneNode(true);
                        content.querySelectorAll('button,[role="button"],script,style,noscript,template,svg,[hidden],[aria-hidden="true"],sup')
                          .forEach(e => e.remove());
                        const interfaceLine = /^(?:(?:рейтинг и источники|оценка и источники|источники|ещ[её] варианты|rating and sources|sources|more options)$|(?:ответ в режиме ии|ai mode (?:answer|response))\s*[,.:]|(?:исходный запрос|original (?:query|prompt))\s*:)/i;
                        const isAnswerLine = s => s && !label.test(s) && !interfaceLine.test(s);
                        const paragraphs = [...content.querySelectorAll('p,li')]
                          .map(e => e.textContent.trim()).filter(isAnswerLine);
                        content.querySelectorAll('p,li,div,br').forEach(e => e.append('\n'));
                        const lines = content.textContent.split(/\n+/).map(s => s.trim()).filter(s =>
                          isAnswerLine(s) && !/^(Show more|Show less|Показать (?:ещё|еще|больше)|Свернуть)$/i.test(s));
                        const text = [...new Set(paragraphs.join('\n\n').length >= 45 ? paragraphs : lines)].join('\n\n');
                        if (text.length >= 45 && text.length <= 3500) {
                          const source = [...box.querySelectorAll('a[href]')].map(a => new URL(a.href))
                            .find(url => /^https?:$/.test(url.protocol) && !/(^|\.)google\.[a-z.]+$/i.test(url.hostname));
                          return { Text: text, Source: source?.href ?? null };
                        }
                        if (region) break;
                      }
                      return null;
                    })()
                    """).WaitAsync(token);
                if (JsonSerializer.Deserialize<OverviewContent>(json) is { } content &&
                    CleanOverviewText(content.Text) is { Length: >= 20 } answer)
                {
                    using var imagesTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    imagesTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    Uri? source = Uri.TryCreate(content.Source, UriKind.Absolute, out var link) &&
                        link.Scheme is "https" or "http" ? link : null;
                    return new(answer, await FindImagesAsync(browser, address, imagesTimeout.Token), source);
                }
            }
            return null;
        }
        finally
        {
            host.Close();
        }
    }

    internal static string CleanOverviewText(string text)
    {
        const string selectionMarker = @"(?i)\[\s*(?:начало\s+выделения|конец\s+выделения|(?:start|end)\s+of\s+(?:selection|highlight)|(?:selection|highlight)\s+(?:start|end))\s*\]";
        const string interfaceLine = @"(?i)^(?:(?:рейтинг и источники|оценка и источники|источники|ещ[её] варианты|rating and sources|sources|more options)$|(?:ответ в режиме ии|ai mode (?:answer|response))\s*[,.:]|(?:исходный запрос|original (?:query|prompt))\s*:)";
        string clean = string.Join("\n", Regex.Replace(text, selectionMarker, string.Empty)
            .Split('\n').Where(line => !Regex.IsMatch(line.Trim(), interfaceLine)));
        clean = Regex.Replace(clean, @"[^\S\r\n]{2,}", " ");
        clean = Regex.Replace(clean, @"(?m)^[^\S\r\n]+|[^\S\r\n]+$", string.Empty);
        return Regex.Replace(clean, @"(?:\r?\n){3,}", "\n\n").Trim();
    }

    private static async Task<string[]> FindImagesAsync(WebView2CompositionControl browser, Uri address, CancellationToken token)
    {
        try
        {
            browser.Source = new UriBuilder(address) { Query = address.Query.TrimStart('?') + "&tbm=isch" }.Uri;
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(400, token);
                string json = await browser.ExecuteScriptAsync("""
                    (() => {
                      const params = new URLSearchParams(location.search);
                      if (!["www.google.com", "google.com"].includes(location.hostname) ||
                          (params.get("tbm") !== "isch" && params.get("udm") !== "2")) return [];
                      const urls = [...document.querySelectorAll('#search img,#rso img,#islrg img,#islmp img,[role="main"] img')]
                        .filter(image => image.naturalWidth >= 90 && image.naturalHeight >= 65)
                        .map(image => {
                          const thumb = image.currentSrc || image.src;
                          if (!/^https:\/\/(?:[\w-]+\.)?(?:gstatic\.com|googleusercontent\.com)\//i.test(thumb) &&
                              !(thumb.startsWith("data:image/") && thumb.length < 200000)) return null;
                          const link = image.closest('a[href]');
                          const original = image.dataset.iurl || (link && new URL(link.href, location.href).searchParams.get('imgurl'));
                          return original?.startsWith('https://') ? thumb + '\n' + original : thumb;
                        }).filter(Boolean);
                      return [...new Set(urls)].slice(0, 2);
                    })()
                    """).WaitAsync(token);
                if (JsonSerializer.Deserialize<string[]>(json) is { Length: > 0 } results)
                    return results;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or
                                      System.Runtime.InteropServices.COMException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine(error.Message);
        }
        return [];
    }
}
