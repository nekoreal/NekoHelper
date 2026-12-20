using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NekoHelper.App;

public partial class MusicSearchWindow : Window
{
    private sealed record FolderChoice(string Label, string? Folder);
    private readonly MusicWidget library;
    private readonly Func<Uri, Task> openSearchSite;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer positionTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer bufferingTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private CancellationTokenSource? search;
    private CancellationTokenSource? previewLoad;
    private MediaPlayer? preview;
    private bool streaming;
    private bool alternatePreview;
    private bool closing;
    private PreviewAudioStream? streamServer;
    private TimeSpan streamDuration;
    private TimeSpan streamPosition;
    private long streamProgressAt;

    private bool IsLocal => SearchMode.SelectedIndex == 2;
    private int page = 1;
    private bool updatingPosition;
    private bool downloading;
    private string? queuedQuery;
    private string? rankedYouTubeQuery;
    private CatalogTrack[] rankedYouTubeTracks = [];

    internal MusicSearchWindow(MusicWidget library, Func<Uri, Task> openSearchSite)
    {
        this.library = library;
        this.openSearchSite = openSearchSite;
        InitializeComponent();
        MaxHeight = Math.Max(1, SystemParameters.WorkArea.Height - 24);
        SizeChanged += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            if (IsVisible && double.IsFinite(Top))
                Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - ActualHeight));
        };
        PreviewVolume.SetBinding(RangeBase.ValueProperty, new Binding(nameof(Slider.Value))
        {
            Source = library.LibraryVolume, Mode = BindingMode.TwoWay
        });
        positionTimer.Tick += (_, _) =>
        {
            if (streaming && Environment.TickCount64 - streamProgressAt >= 1200)
                BeginStreamBuffering();
            UpdatePosition();
        };
        bufferingTimer.Tick += (_, _) =>
        {
            ClosePreview();
            PlaybackStatus.Text = "Аудиопоток не ответил. Нажми «Играть», чтобы попробовать снова.";
        };
        Loaded += (_, _) => Query.Focus();
    }

    internal void SetSearchQuery(string query)
    {
        if (downloading)
        {
            queuedQuery = query;
            return;
        }
        string text = query.Trim();
        if (text.Length > Query.MaxLength)
            text = text[..Query.MaxLength];
        if (Query.Text == text)
            _ = SearchAsync(1, delay: false);
        else
            Query.Text = text;
        Query.Focus();
        Query.CaretIndex = Query.Text.Length;
    }

    private async void QueryChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchSites is not null)
            SearchSites.IsEnabled = Query.Text.Trim().Length > 0;
        await SearchAsync(1, delay: true);
    }

    private async void ChangeSearchMode(object sender, SelectionChangedEventArgs e)
    {
        if (SearchSites is null || Results is null)
            return;
        SearchSites.Visibility = IsLocal ? Visibility.Collapsed : Visibility.Visible;
        await SearchAsync(1, delay: false);
    }

    private async void OpenSearchSite(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || Query.Text.Trim() is not { Length: > 0 } query)
            return;
        string term = Uri.EscapeDataString(query);
        string? address = button.Tag switch
        {
            "YandexMusic" => $"https://music.yandex.ru/search?text={term}",
            "YouTubeMusic" => $"https://music.youtube.com/search?q={term}",
            "YandexLyrics" => $"https://yandex.ru/search/?text={Uri.EscapeDataString(query + (Regex.IsMatch(query, @"\p{IsCyrillic}") ? " текст песни" : " lyrics"))}",
            _ => null
        };
        if (address is null)
            return;
        StopPlayback();
        Hide();
        await openSearchSite(new Uri(address));
    }
    private async void PreviousPage(object sender, RoutedEventArgs e) => await SearchAsync(page - 1, delay: false);
    private async void NextPage(object sender, RoutedEventArgs e) => await SearchAsync(page + 1, delay: false);

    private async void ScrollResults(object sender, MouseWheelEventArgs e)
    {
        if (search is not null || downloading)
            return;
        if (e.Delta < 0 && More.IsVisible)
        {
            e.Handled = true;
            await SearchAsync(page + 1, delay: false);
        }
        else if (e.Delta > 0 && Back.IsVisible)
        {
            e.Handled = true;
            await SearchAsync(page - 1, delay: false);
        }
    }

    private async Task SearchAsync(int nextPage, bool delay)
    {
        if (Results is null || downloading)
            return;
        search?.Cancel();
        search = null;
        Results.ItemsSource = null;
        Back.Visibility = More.Visibility = Visibility.Collapsed;
        string query = Query.Text.Trim();
        if (IsLocal)
        {
            ShowLibraryPage(query, nextPage);
            return;
        }
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        search = operation;
        bool youtube = SearchMode.SelectedIndex == 0;
        Status.Text = query.Length < 2 ? "Введи название, исполнителя или строчку песни" : "Ищу музыку…";
        try
        {
            if (query.Length < 2)
                return;
            if (delay)
                await Task.Delay(400, operation.Token);
            var result = youtube
                ? await SearchYouTubePageAsync(query, nextPage, operation.Token)
                : await MusicCatalog.SearchAsync(query, nextPage, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            page = nextPage;
            Results.ItemsSource = result.Tracks;
            Results.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            Back.Visibility = page > 1 ? Visibility.Visible : Visibility.Collapsed;
            More.Visibility = result.HasMore ? Visibility.Visible : Visibility.Collapsed;
            string source = youtube ? "YouTube" : "Internet Archive";
            Status.Text = result.Tracks.Length > 0 ? $"Результаты · {source}" :
                result.HasMore ? "На этой странице нет доступных треков." : $"Треки в {source} не нашлись.";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException
            or InvalidOperationException or KeyNotFoundException)
        {
            if (!operation.IsCancellationRequested)
                Status.Text = youtube && error is IOException
                    ? error.Message
                    : "Каталог сейчас недоступен. Нажми Enter, чтобы повторить поиск.";
        }
        finally
        {
            if (search == operation)
                search = null;
        }
    }

    private async Task<(CatalogTrack[] Tracks, bool HasMore)> SearchYouTubePageAsync(
        string query, int nextPage, CancellationToken token)
    {
        if (rankedYouTubeQuery != query || nextPage == 1 && page == 1)
        {
            var ranked = await YouTubeMusicCatalog.SearchAsync(query, token);
            token.ThrowIfCancellationRequested();
            rankedYouTubeQuery = query;
            rankedYouTubeTracks = ranked;
        }
        int skip = (nextPage - 1) * MusicCatalog.PageSize;
        return (rankedYouTubeTracks.Skip(skip).Take(MusicCatalog.PageSize).ToArray(),
            rankedYouTubeTracks.Length > skip + MusicCatalog.PageSize);
    }

    private void ShowLibraryPage(string query, int nextPage)
    {
        var tracks = MusicTrackMatch.SearchLocal(library.LibraryTracks, query)
            .Skip((nextPage - 1) * MusicCatalog.PageSize).Take(MusicCatalog.PageSize + 1).ToArray();
        page = nextPage;
        Results.ItemsSource = tracks.Take(MusicCatalog.PageSize).ToArray();
        Back.Visibility = page > 1 ? Visibility.Visible : Visibility.Collapsed;
        More.Visibility = tracks.Length > MusicCatalog.PageSize ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = tracks.Length > 0 ? "В моей библиотеке" : "В библиотеке нет подходящих треков.";
    }

    private void ResultChanged(object sender, SelectionChangedEventArgs e)
    {
        ClosePreview();
        Controls.Visibility = Results.SelectedItem is CatalogTrack or LocalMusicTrack ? Visibility.Visible : Visibility.Collapsed;
        DownloadButtons.Visibility = Results.SelectedItem is CatalogTrack ? Visibility.Visible : Visibility.Collapsed;
        EditButton.Visibility = DeleteLocalButton.Visibility =
            Results.SelectedItem is LocalMusicTrack ? Visibility.Visible : Visibility.Collapsed;
        CategoryPanel.Visibility = Visibility.Collapsed;
        TrackEditor.Visibility = Visibility.Collapsed;
        PlaybackStatus.Text = "";
    }

    private async void Play(object sender, RoutedEventArgs e) => await PlaySelectedAsync();

    private async Task PlaySelectedAsync(bool alternate = false)
    {
        if (previewLoad is not null)
            return;
        if (streaming)
        {
            library.Pause();
            await PlayStreamAsync();
            return;
        }
        if (preview is not null)
        {
            library.Pause();
            preview.Play();
            positionTimer.Start();
            return;
        }
        if (Results.SelectedItem is LocalMusicTrack local)
        {
            if (File.Exists(local.Path))
                OpenPreview(new Uri(local.Path));
            else
                PlaybackStatus.Text = "Файл трека больше недоступен.";
            return;
        }
        if (Results.SelectedItem is not CatalogTrack track)
            return;

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        previewLoad = operation;
        alternatePreview = alternate;
        bool sourceResolved = false;
        try
        {
            PlayButton.IsEnabled = false;
            PlaybackStatus.Text = "Подключаюсь к аудиопотоку…";
            var stream = track.Audio is { } direct
                ? (Address: direct, Size: (long?)null)
                : await YouTubeMusicCatalog.ResolveStreamAsync(track.Source, operation.Token, alternate);
            operation.Token.ThrowIfCancellationRequested();
            sourceResolved = true;

            await OpenStreamAsync(stream.Address, operation.Token, stream.Size);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException
            or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (!operation.IsCancellationRequested)
            {
                ClosePreview();
                PlaybackStatus.Text = sourceResolved
                    ? $"Не удалось запустить встроенный плеер ({error.HResult:X8})."
                    : "Источник не отдал ссылку для предпрослушивания.";
            }
        }
        finally
        {
            if (previewLoad == operation)
            {
                previewLoad = null;
                PlayButton.IsEnabled = true;
            }
        }
    }

    private async Task OpenStreamAsync(Uri address, CancellationToken token, long? size)
    {
        if (StreamView.CoreWebView2 is null)
        {
            string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NekoHelper", "MusicBrowser");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile).WaitAsync(token);
            await StreamView.EnsureCoreWebView2Async(environment).WaitAsync(token);
            token.ThrowIfCancellationRequested();
        }
        var browser = StreamView.CoreWebView2 ?? throw new InvalidOperationException("WebView2 недоступен.");
        browser.WebMessageReceived -= StreamChanged;
        browser.WebMessageReceived += StreamChanged;
        browser.DOMContentLoaded += StreamReady;
        browser.IsMuted = true;
        streaming = true;
        streamProgressAt = Environment.TickCount64;
        positionTimer.Start();
        bufferingTimer.Start();
        library.Pause();
        string volume = JsonSerializer.Serialize(PreviewVolume.Value);
        streamServer = new PreviewAudioStream(address, $$"""
            <!doctype html><audio preload="auto" src="audio"></audio><script>
            const audio = document.querySelector('audio');
            function report(state, failure = "") {
                chrome.webview.postMessage({ state, length: Number.isFinite(audio.duration) ? audio.duration : 0,
                    position: audio.currentTime, advancing: !audio.paused && !audio.seeking && audio.readyState >= 3,
                    failure: failure || (audio.error ? String(audio.error.code) : "") });
            }
            for (const event of ['waiting','seeking','durationchange','timeupdate','ended','error'])
                audio.addEventListener(event, () => report(event));
            audio.volume = {{volume}};
            </script>
            """, size);
        browser.Navigate(streamServer.Address.AbsoluteUri);
    }

    private async void StreamReady(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2DOMContentLoadedEventArgs e)
    {
        if (sender is not CoreWebView2 browser || !streaming || browser.Source != streamServer?.Address.AbsoluteUri)
            return;
        browser.DOMContentLoaded -= StreamReady;
        await PlayStreamAsync();
    }

    private async Task PlayStreamAsync()
    {
        var server = streamServer;
        try
        {
            await StreamView.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                """{"expression":"audio.play().catch(e => report('error', e.name))","userGesture":true}""");
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (streaming && streamServer == server)
            {
                ClosePreview();
                PlaybackStatus.Text = "Не удалось запустить аудиопоток.";
            }
        }
    }

    private async void StreamChanged(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!streaming || streamServer?.Address.AbsoluteUri != e.Source)
            return;
        using var message = JsonDocument.Parse(e.WebMessageAsJson);
        var data = message.RootElement;
        streamDuration = TimeSpan.FromSeconds(data.GetProperty("length").GetDouble());
        TimeSpan previous = streamPosition;
        streamPosition = TimeSpan.FromSeconds(data.GetProperty("position").GetDouble());
        switch (data.GetProperty("state").GetString())
        {
            case "timeupdate" when streamPosition > previous && data.GetProperty("advancing").GetBoolean():
                streamProgressAt = Environment.TickCount64;
                bufferingTimer.Stop();
                StreamView.CoreWebView2.IsMuted = false;
                PlaybackStatus.Text = "";
                break;
            case "waiting":
            case "seeking":
                BeginStreamBuffering();
                break;
            case "ended": StopPlayback(); break;
            case "error":
                if (streamPosition == TimeSpan.Zero && !alternatePreview && !downloading &&
                    Results.SelectedItem is CatalogTrack { Audio: null } && previewLoad is null)
                {
                    ClosePreview();
                    await PlaySelectedAsync(alternate: true);
                    return;
                }
                ClosePreview();
                string? failure = data.GetProperty("failure").GetString();
                PlaybackStatus.Text = string.IsNullOrEmpty(failure)
                    ? "Не удалось воспроизвести аудиопоток."
                    : $"Не удалось воспроизвести аудиопоток ({failure}).";
                break;
        }
        UpdatePosition();
    }

    private void BeginStreamBuffering()
    {
        if (StreamView.CoreWebView2 is { IsMuted: false } browser)
            browser.IsMuted = true;
        if (!bufferingTimer.IsEnabled)
            bufferingTimer.Start();
        PlaybackStatus.Text = "Буферизация…";
    }

    private void OpenPreview(Uri address)
    {
        var player = new MediaPlayer { Volume = PreviewVolume.Value };
        preview = player;
        player.MediaOpened += (_, _) => { if (preview == player) { PlaybackStatus.Text = ""; UpdatePosition(); } };
        player.MediaEnded += (_, _) => { if (preview == player) StopPlayback(); };
        player.MediaFailed += (_, _) =>
        {
            if (preview != player)
                return;
            ClosePreview();
            PlaybackStatus.Text = "Не удалось воспроизвести аудио.";
        };
        player.Open(address);
        library.Pause();
        player.Play();
        positionTimer.Start();
        PlaybackStatus.Text = "";
    }

    private void ChangePreviewVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (streaming)
            _ = StreamView.CoreWebView2.ExecuteScriptAsync($"audio.volume = {JsonSerializer.Serialize(e.NewValue)}");
        if (preview is not null)
            preview.Volume = e.NewValue;
    }

    private void ShowTrackEditor(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not LocalMusicTrack track)
            return;
        EditTitle.Text = track.Title;
        EditFolder.ItemsSource = library.LibraryFolders;
        EditFolder.SelectedItem = track.Folder;
        TrackEditor.Visibility = Visibility.Visible;
        EditTitle.Focus();
        EditTitle.SelectAll();
    }

    private void DeleteLocalTrack(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not LocalMusicTrack track)
            return;
        try
        {
            if (!library.DeleteTrack(track, this, ClosePreview))
                return;
            ShowLibraryPage(Query.Text.Trim(), 1);
            Status.Text = $"«{track.Title}» отправлен в корзину.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PlaybackStatus.Text = "Не удалось отправить трек в корзину.";
        }
    }

    private void SaveTrackEdit(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not LocalMusicTrack track || EditFolder.SelectedItem is not MusicFolder folder)
            return;
        string title = EditTitle.Text.Trim();
        if (!ValidFolder(title))
        {
            PlaybackStatus.Text = "Введи допустимое имя файла без специальных символов.";
            return;
        }
        try
        {
            ClosePreview();
            string path = library.EditTrack(track, folder, title);
            Query.Text = title;
            ShowLibraryPage(title, 1);
            Results.SelectedItem = Results.Items.OfType<LocalMusicTrack>().FirstOrDefault(item => item.Path == path);
            Status.Text = "Название и категория сохранены.";
        }
        catch (IOException error)
        {
            PlaybackStatus.Text = error.Message;
        }
        catch (UnauthorizedAccessException)
        {
            PlaybackStatus.Text = "Проверь доступ к файлу и папке.";
        }
    }

    private void Stop(object sender, RoutedEventArgs e) => StopPlayback();

    private void StopPlayback()
    {
        ClosePreview();
        PlaybackStatus.Text = "";
    }

    private void UpdatePosition()
    {
        updatingPosition = true;
        try
        {
            TimeSpan current = streaming ? streamPosition : preview?.Position ?? TimeSpan.Zero;
            TimeSpan length = streaming ? streamDuration
                : preview?.NaturalDuration is { HasTimeSpan: true } duration ? duration.TimeSpan : TimeSpan.Zero;
            Position.IsEnabled = length > TimeSpan.Zero && streamServer?.SupportsSeeking != false;
            Position.Maximum = Math.Max(1, length.TotalSeconds);
            if (!Position.IsMouseCaptureWithin)
                Position.Value = current.TotalSeconds;
            TimeSpan? known = (Results.SelectedItem as CatalogTrack)?.Duration;
            Time.Text = length > TimeSpan.Zero ? $"{CatalogTrack.FormatTime(current)} / {CatalogTrack.FormatTime(length)}" :
                known is { } total ? CatalogTrack.FormatTime(total) : "";
        }
        finally { updatingPosition = false; }
    }

    private void Seek(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingPosition || Position.IsMouseCaptureWithin)
            return;
        SeekTo(e.NewValue);
    }

    private void SeekAfterDrag(object sender, MouseEventArgs e)
    {
        if (Position.IsEnabled && !Position.IsMouseCaptureWithin)
            SeekTo(Position.Value);
    }

    private void SeekTo(double seconds)
    {
        if (streaming && streamDuration > TimeSpan.Zero)
        {
            BeginStreamBuffering();
            _ = StreamView.CoreWebView2.ExecuteScriptAsync($"audio.currentTime = {JsonSerializer.Serialize(seconds)}");
        }
        else if (preview?.NaturalDuration is { HasTimeSpan: true })
            preview.Position = TimeSpan.FromSeconds(seconds);
    }

    private void ClosePreview()
    {
        previewLoad?.Cancel();
        bufferingTimer.Stop();
        if (streaming && StreamView.CoreWebView2 is { } activeBrowser)
            activeBrowser.IsMuted = true;
        streamServer?.Dispose();
        streamServer = null;
        if (streaming)
        {
            streaming = false;
            streamPosition = streamDuration = TimeSpan.Zero;
            if (!closing && StreamView.CoreWebView2 is { } browser)
            {
                browser.WebMessageReceived -= StreamChanged;
                browser.DOMContentLoaded -= StreamReady;
                browser.Navigate("about:blank");
            }
        }
        positionTimer.Stop();
        MediaPlayer? player = preview;
        preview = null;
        player?.Close();
        UpdatePosition();
    }

    private async void DownloadGeneral(object sender, RoutedEventArgs e) => await DownloadAsync(null);

    private void ShowCategories(object sender, RoutedEventArgs e)
    {
        CategoryPanel.Visibility = Visibility.Visible;
        CategoryInput.Clear();
        UpdateCategories();
        CategoryInput.Focus();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => CategoryInput.BringIntoView()));
    }

    private void UpdateCategories(object sender, TextChangedEventArgs e) => UpdateCategories();

    private void UpdateCategories()
    {
        if (Categories is null)
            return;
        string term = CategoryInput.Text.Trim();
        string root = library.LibraryFolder;
        var folders = new List<FolderChoice> { new("Общая", null) };
        try
        {
            if (Directory.Exists(root))
                folders.AddRange(Directory.EnumerateDirectories(root)
                    .Select(Path.GetFileName).OfType<string>()
                    .Order(StringComparer.CurrentCultureIgnoreCase)
                    .Select(name => new FolderChoice(name, name)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PlaybackStatus.Text = "Не удалось прочитать список папок.";
        }
        string spoken = AppCommandNames.PronunciationKey(term);
        var matches = AppCommandNames.MatchByName(folders, folder => folder.Label, term, allowApproximate: true);
        var choices = matches.Concat(folders.Where(folder =>
            folder.Label.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
            (spoken.Length > 0 && AppCommandNames.PronunciationKey(folder.Label).Contains(spoken, StringComparison.Ordinal))))
            .Distinct().ToList();
        if (ValidFolder(term) && !folders.Any(folder =>
            folder.Label.Equals(term, StringComparison.OrdinalIgnoreCase) ||
            (spoken.Length > 0 && AppCommandNames.PronunciationKey(folder.Label) == spoken)))
            choices.Add(new($"Создать «{term}»", term));
        Categories.ItemsSource = choices;
    }

    private async void ChooseCategory(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Categories, e.OriginalSource as DependencyObject) is ListBoxItem { Content: FolderChoice choice })
            await DownloadAsync(choice.Folder);
    }

    private async Task DownloadAsync(string? folder)
    {
        if (downloading || Results.SelectedItem is not CatalogTrack track)
            return;
        downloading = true;
        previewLoad?.Cancel();
        SearchMode.IsEnabled = Query.IsEnabled = Results.IsEnabled = Back.IsEnabled = More.IsEnabled = Controls.IsEnabled = CategoryPanel.IsEnabled = false;
        PlaybackStatus.Text = "Скачиваю трек…";
        string? partial = null;
        CancellationToken token = lifetime.Token;
        try
        {
            string root = library.LibraryFolder;
            string destination = folder is null ? root : Path.Combine(root, folder);
            if (folder is not null && (!ValidFolder(folder) ||
                (Directory.Exists(destination) && File.GetAttributes(destination).HasFlag(FileAttributes.ReparsePoint))))
                throw new IOException("Invalid category");
            Directory.CreateDirectory(destination);
            partial = Path.Combine(destination, $".{Guid.NewGuid():N}.part");
            await MusicCatalog.FetchAsync(track, partial, token);
            token.ThrowIfCancellationRequested();
            string title = SafeTitle(track.Title);
            string output = Path.Combine(destination, title + track.Extension);
            for (int suffix = 2; File.Exists(output); suffix++)
                output = Path.Combine(destination, $"{title} ({suffix}){track.Extension}");
            File.Move(partial, output);
            library.RefreshLibrary();
            Query.Clear();
            Results.ItemsSource = null;
            Back.Visibility = More.Visibility = Visibility.Collapsed;
            Status.Text = $"Сохранено в «{folder ?? "Общая"}». Что ищем дальше?";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            PlaybackStatus.Text = "Не удалось сохранить трек. Проверь доступ к папке и интернет.";
        }
        finally
        {
            TryDelete(partial);
            downloading = false;
            SearchMode.IsEnabled = Query.IsEnabled = Results.IsEnabled = Back.IsEnabled = More.IsEnabled = Controls.IsEnabled = CategoryPanel.IsEnabled = true;
            if (!token.IsCancellationRequested && queuedQuery is { } query)
            {
                queuedQuery = null;
                SetSearchQuery(query);
            }
            else if (!token.IsCancellationRequested && Results.SelectedItem is null)
                Query.Focus();
        }
    }

    private static string SafeTitle(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string name = new string(title.Select(character => invalid.Contains(character) ? '_' : character).Take(110).ToArray()).Trim(' ', '.');
        return name.Length == 0 ? "Трек" : ReservedName(name) ? $"_{name}" : name;
    }

    private static bool ValidFolder(string name) => name.Length > 0 && name != "." && name != ".." &&
        name == name.TrimEnd(' ', '.') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !ReservedName(name);

    private static bool ReservedName(string name) => Regex.IsMatch(name,
        @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static void TryDelete(string? path)
    {
        if (path is null)
            return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (TrackEditor.Visibility == Visibility.Visible)
            {
                TrackEditor.Visibility = Visibility.Collapsed;
                EditButton.Focus();
            }
            else if (CategoryPanel.Visibility == Visibility.Visible && !downloading)
            {
                CategoryPanel.Visibility = Visibility.Collapsed;
                PlayButton.Focus();
            }
            else
                Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (CategoryInput.IsKeyboardFocused || Categories.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            var choice = Categories.SelectedItem as FolderChoice;
            if (choice is null && Categories.Items.Count == 1)
                choice = Categories.Items[0] as FolderChoice;
            if (choice is not null)
                await DownloadAsync(choice.Folder);
        }
        else if (e.Key == Key.Enter && EditTitle.IsKeyboardFocused)
        {
            e.Handled = true;
            SaveTrackEdit(sender, e);
        }
        else if (e.Key == Key.Enter && Query.IsKeyboardFocused)
        {
            e.Handled = true;
            await SearchAsync(1, delay: false);
        }
    }

    private void ClosePanel(object sender, RoutedEventArgs e) => Close();

    internal void HideForOverlay()
    {
        StopPlayback();
        Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        closing = true;
        lifetime.Cancel();
        ClosePreview();
        StreamView.Dispose();
        lifetime.Dispose();
        base.OnClosed(e);
    }
}
