using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace NekoHelper.App;

internal sealed record GoogleOverview(string Text, string[] Images);

internal static class GoogleAnswer
{
    public static async Task<GoogleOverview?> FindAsync(Uri address, string question, CoreWebView2Environment environment, CancellationToken token)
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
                            box.tagName === 'BODY' || box.querySelector('h3 a,a h3')) break;
                        const content = box.cloneNode(true);
                        content.querySelectorAll('button,[role="button"],script,style,[aria-hidden="true"],sup')
                          .forEach(e => e.remove());
                        const paragraphs = [...content.querySelectorAll('p,li')]
                          .map(e => e.textContent.trim()).filter(Boolean);
                        const lines = (box.innerText || '').split(/\n+/).map(s => s.trim()).filter(s =>
                          s && !label.test(s) && !/^(Show more|Show less|Показать (?:ещё|еще|больше)|Свернуть)$/i.test(s));
                        const text = (paragraphs.join('\n\n').length >= 45 ? paragraphs : lines).join('\n\n');
                        if (text.length >= 45 && text.length <= 3500) return text;
                        if (region) break;
                      }
                      return null;
                    })()
                    """).WaitAsync(token);
                if (JsonSerializer.Deserialize<string>(json) is { Length: > 0 } answer && MatchesQuestion(answer, question))
                {
                    using var imagesTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    imagesTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    return new(answer, await FindImagesAsync(browser, address, imagesTimeout.Token));
                }
            }
            return null;
        }
        finally
        {
            host.Close();
        }
    }

    internal static bool MatchesQuestion(string answer, string question)
    {
        string[] common = ["такое", "такой", "такая", "почему", "зачем", "можно", "какой", "какая",
            "разница", "расскажи", "объясни", "значит", "означает", "значение", "является", "который"];
        string[] terms = Regex.Matches(question.ToLowerInvariant().Replace('ё', 'е'), @"[\p{L}\p{N}]{4,}")
            .Select(match => match.Value).Where(word => !common.Contains(word))
            .Select(word => word[..Math.Min(word.Length, 5)]).Distinct().ToArray();
        if (terms.Length == 0)
            return true;
        var words = Regex.Matches(answer.ToLowerInvariant().Replace('ё', 'е'), @"[\p{L}\p{N}]+")
            .Select(match => match.Value);
        return words.Any(word => terms.Any(term => word.StartsWith(term, StringComparison.Ordinal)));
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
