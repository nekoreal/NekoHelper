using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;

namespace NekoHelper.App;

internal sealed record MusicFolder(string Label, string Path);

internal sealed record LocalMusicTrack(string Path, MusicFolder Folder)
{
    public string Title => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string Credit => Folder.Label;
    public string Location => Path;
}

public partial class MusicWidget : UserControl, IDisposable
{
    private sealed record Category(string Name, string[] Tracks, string Folder);
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac" };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private MediaPlayer? player;
    private MusicSearchWindow? searchWindow;
    private string libraryFolder = DefaultFolder;
    private Category? category;
    private int index;
    private int[]? shuffledOrder;
    private bool mediaOpened;
    private Dictionary<string, MusicPlaybackPreference> playbackPreferences = new(StringComparer.OrdinalIgnoreCase);
    private bool playing;
    private bool updating;
    private bool resumable;

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoHelper", "Music");
    public event Action<double>? VolumeChanged;
    internal event Action<Dictionary<string, MusicPlaybackPreference>>? PlaybackPreferencesChanged;
    internal Func<Uri, Task>? OpenSearchSiteAsync { get; set; }
    internal OverlayNotifications? Notifications { get; set; }
    internal CancellationToken DownloadLifetime { get; set; }
    internal string LibraryFolder => libraryFolder;
    internal Slider LibraryVolume => VolumeSlider;
    internal MusicFolder[] LibraryFolders => CategoryPicker.Items.OfType<Category>()
        .Select(item => new MusicFolder(item.Name, item.Folder)).ToArray();
    internal IEnumerable<LocalMusicTrack> LibraryTracks => CategoryPicker.Items.OfType<Category>()
        .SelectMany(item => item.Tracks
            .Where(track => !string.Equals(item.Folder, libraryFolder, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetDirectoryName(track), libraryFolder, StringComparison.OrdinalIgnoreCase))
            .Select(track => new LocalMusicTrack(track, new(item.Name, item.Folder))));

    internal void RestorePlaybackPreferences(Dictionary<string, MusicPlaybackPreference>? preferences)
    {
        if (preferences is null)
            return;
        foreach (var (folder, preference) in preferences)
            playbackPreferences[folder] = preference;
    }

    private MusicPlaybackPreference PlaybackPreference => category is { } selected &&
        playbackPreferences.TryGetValue(selected.Folder, out var saved) ? saved : new(null, false);

    private void SavePlaybackPreference(MusicPlaybackPreference preference)
    {
        if (category is null || preference == PlaybackPreference)
            return;
        playbackPreferences[category.Folder] = preference;
        PlaybackPreferencesChanged?.Invoke(new(playbackPreferences, StringComparer.OrdinalIgnoreCase));
    }

    private void RememberTrack()
    {
        if (mediaOpened && playing && CurrentTrack is { } track)
            SavePlaybackPreference(PlaybackPreference with { Track = track });
    }

    internal void RefreshLibrary() => LoadFolder(libraryFolder, VolumeSlider.Value);

    internal string EditTrack(LocalMusicTrack track, MusicFolder folder, string title)
    {
        if (!LibraryTracks.Any(item => item.Path == track.Path) || !LibraryFolders.Contains(folder))
            throw new IOException("Музыкальная библиотека изменилась.");
        string destination = Path.Combine(folder.Path, title + Path.GetExtension(track.Path));
        if (destination == track.Path)
            return destination;
        if (!destination.Equals(track.Path, StringComparison.OrdinalIgnoreCase) && File.Exists(destination))
            throw new IOException("В этой категории уже есть трек с таким названием.");
        bool current = string.Equals(CurrentTrack, track.Path, StringComparison.OrdinalIgnoreCase);
        bool wasPlaying = playing;
        string? activeFolder = category?.Folder;
        TimeSpan? resumeAt = current ? player?.Position : null;
        if (current)
            Stop();
        try
        {
            File.Move(track.Path, destination);
        }
        catch
        {
            if (resumeAt is { } position && File.Exists(track.Path))
                Play(position, wasPlaying);
            throw;
        }
        foreach (string scope in new[] { libraryFolder, track.Folder.Path }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!playbackPreferences.TryGetValue(scope, out var saved) ||
                !string.Equals(saved.Track, track.Path, StringComparison.OrdinalIgnoreCase))
                continue;
            bool staysInScope = scope.Equals(libraryFolder, StringComparison.OrdinalIgnoreCase) ||
                scope.Equals(folder.Path, StringComparison.OrdinalIgnoreCase);
            playbackPreferences[scope] = saved with { Track = staysInScope ? destination : null };
            PlaybackPreferencesChanged?.Invoke(new(playbackPreferences, StringComparer.OrdinalIgnoreCase));
        }
        RefreshLibrary();
        string nextScope = activeFolder == libraryFolder ? libraryFolder : folder.Path;
        if (current && CategoryPicker.Items.OfType<Category>()
            .FirstOrDefault(item => item.Folder == nextScope && item.Tracks.Contains(destination, StringComparer.OrdinalIgnoreCase)) is { } selected)
        {
            updating = true;
            try { CategoryPicker.SelectedItem = selected; }
            finally { updating = false; }
            category = selected;
            index = Array.FindIndex(selected.Tracks, file => file.Equals(destination, StringComparison.OrdinalIgnoreCase));
            UpdateLabels();
            if (resumeAt is { } position)
                Play(position, wasPlaying);
        }
        return destination;
    }

    internal bool DeleteTrack(LocalMusicTrack track, Window owner, Action? beforeDelete = null)
    {
        if (!LibraryTracks.Any(item => item.Path == track.Path))
            throw new IOException("Музыкальная библиотека изменилась.");
        if (MessageBox.Show(owner, $"Отправить «{track.Title}» в корзину?", "Удаление трека",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return false;
        beforeDelete?.Invoke();
        bool current = string.Equals(CurrentTrack, track.Path, StringComparison.OrdinalIgnoreCase);
        bool wasPlaying = playing;
        TimeSpan? position = current ? player?.Position : null;
        if (current)
            Stop();
        try
        {
            FileSystem.DeleteFile(track.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        }
        catch
        {
            if (position is { } previous && File.Exists(track.Path))
                Play(previous, wasPlaying);
            throw;
        }
        RefreshLibrary();
        return true;
    }

    public MusicWidget()
    {
        InitializeComponent();
        timer.Tick += (_, _) => RefreshPosition();
    }

    public string? LoadFolder(string path, double volume)
    {
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            Directory.CreateDirectory(path);
            var categories = new List<Category> { new("Общая", TracksIn(path), path) };
            categories.AddRange(Directory.EnumerateDirectories(path).Order(StringComparer.CurrentCultureIgnoreCase)
                .Select(folder => new Category(Path.GetFileName(folder), TracksIn(folder), folder)));
            categories[0] = categories[0] with { Tracks = categories.SelectMany(item => item.Tracks).ToArray() };

            string? previousFile = CurrentTrack;
            var previousCategory = categories.FirstOrDefault(item => item.Folder == category?.Folder);
            int previousIndex = previousFile is null || previousCategory is null ? -1 :
                Array.FindIndex(previousCategory.Tracks, path => path.Equals(previousFile, StringComparison.OrdinalIgnoreCase));
            var selected = previousCategory ?? categories[0];
            libraryFolder = path;
            if (category is null || !selected.Tracks.SequenceEqual(category.Tracks, StringComparer.OrdinalIgnoreCase))
                shuffledOrder = null;
            updating = true;
            try
            {
                CategoryPicker.ItemsSource = categories;
                CategoryPicker.SelectedItem = selected;
                VolumeSlider.Value = Math.Clamp(volume, 0, 1);
            }
            finally { updating = false; }
            if (previousIndex >= 0)
            {
                category = selected;
                index = previousIndex;
                if (player is not null)
                    player.Volume = VolumeSlider.Value;
                UpdateLabels();
            }
            else
                SelectCategory(selected, false);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "Не удалось прочитать музыкальную папку.";
        }
    }

    private static string[] TracksIn(string path) => Directory.EnumerateFiles(path)
        .Where(file => Extensions.Contains(Path.GetExtension(file)))
        .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

    private string? CurrentTrack => category is { Tracks.Length: > 0 } selected ? selected.Tracks[index] : null;

    internal string? Run(MusicAction action, string argument) => action switch
    {
        MusicAction.Play => PlayFromLibrary(),
        MusicAction.Pause => Pause(),
        MusicAction.Stop => Stop(),
        MusicAction.Next => Move(1),
        MusicAction.Previous => Move(-1),
        MusicAction.ToggleOrder => ToggleOrder(),

        MusicAction.Track => PlayTrackByName(argument),
        MusicAction.Volume => SetVolume(argument),
        MusicAction.Louder => ChangeVolumeBy(0.1),
        MusicAction.Quieter => ChangeVolumeBy(-0.1),
        _ => null
    };

    private string? PlayFromLibrary()
    {
        if (CurrentTrack is { } track && File.Exists(track))
            return Play();
        if (LibraryFolders.FirstOrDefault(folder => folder.Path == libraryFolder) is { } general)
            return PlayCategory(general);
        return "В музыкальной библиотеке пока нет доступных треков.";
    }

    internal string? PlayCategory(MusicFolder folder)
    {
        if (CategoryPicker.Items.OfType<Category>().FirstOrDefault(item => item.Folder == folder.Path) is not { } selected)
            return "Эта музыкальная категория больше недоступна.";
        updating = true;
        try { CategoryPicker.SelectedItem = selected; }
        finally { updating = false; }
        if (selected == category && player is not null)
            return Play();
        SelectCategory(selected, false);
        return Play();
    }

    private void SelectCategory(Category selected, bool start)
    {
        CloseTrack();
        category = selected;
        shuffledOrder = null;
        index = InitialTrackIndex(selected.Tracks, PlaybackPreference.Track);
        UpdateLabels();
        if (start)
            Play();
    }

    private static int InitialTrackIndex(string[] tracks, string? lastTrack)
    {
        if (lastTrack is not null)
        {
            int last = Array.FindIndex(tracks, track => track.Equals(lastTrack, StringComparison.OrdinalIgnoreCase));
            if (last >= 0 && File.Exists(tracks[last]))
                return last;
        }
        int[] available = Enumerable.Range(0, tracks.Length).Where(i => File.Exists(tracks[i])).ToArray();
        return available.Length > 0 ? available[Random.Shared.Next(available.Length)] : 0;
    }

    private string? Play(TimeSpan? resumeAt = null, bool startPlaying = true)
    {
        if (CurrentTrack is not { } file)
            return "В этой музыкальной категории пока нет треков.";
        if (player is null)
        {
            if (!File.Exists(file))
                return "Файл трека недоступен. Обнови список музыки в настройках.";
            var opened = new MediaPlayer { Volume = VolumeSlider.Value };
            player = opened;
            opened.MediaOpened += (_, _) =>
            {
                if (player != opened)
                    return;
                if (resumeAt is { } position)
                {
                    opened.Position = position;
                    if (playing)
                        opened.Play();
                }
                mediaOpened = true;
                RememberTrack();
                RefreshPosition();
            };
            opened.MediaEnded += (_, _) => { if (player == opened) Move(1); };
            opened.MediaFailed += (_, _) =>
            {
                if (player != opened)
                    return;
                CloseTrack();
                TrackTitle.Text = $"Не удалось проиграть «{Path.GetFileNameWithoutExtension(file)}».";
            };
            opened.Open(new Uri(file));
        }
        if (startPlaying && resumeAt is null)
            player.Play();
        playing = startPlaying;
        resumable = true;
        RememberTrack();
        if (playing)
            timer.Start();
        UpdateLabels();
        return null;
    }

    internal string? Pause()
    {
        player?.Pause();
        playing = false;
        timer.Stop();
        RefreshPosition();
        UpdateLabels();
        return null;
    }

    private string? Stop()
    {
        CloseTrack();
        UpdateLabels();
        return null;
    }

    private string? Move(int step)
    {
        if (category is not { Tracks.Length: > 0 } selected)
            return "В этой музыкальной категории пока нет треков.";
        CloseTrack();
        int count = selected.Tracks.Length;
        if (PlaybackPreference.Shuffle)
        {
            shuffledOrder ??= CreateShuffledOrder(count, index);
            int position = Array.IndexOf(shuffledOrder, index);
            index = shuffledOrder[(position + step + count) % count];
        }
        else
        {
            index = (index + step + count) % count;
        }
        return Play();
    }

    private static int[] CreateShuffledOrder(int count, int current)
    {
        int[] order = Enumerable.Range(0, count).ToArray();
        (order[0], order[current]) = (order[current], order[0]);
        Random.Shared.Shuffle(order.AsSpan(1));
        return order;
    }

    private string? ToggleOrder()
    {
        if (category is null)
            return "Музыкальная библиотека недоступна.";
        SavePlaybackPreference(PlaybackPreference with { Shuffle = !PlaybackPreference.Shuffle });
        shuffledOrder = null;
        UpdateLabels();
        return null;
    }

    private void TogglePlaybackOrder(object sender, RoutedEventArgs e) => ToggleOrder();

    private void CloseTrack()
    {
        timer.Stop();
        MediaPlayer? current = player;
        player = null;
        current?.Close();
        playing = resumable = mediaOpened = false;
        RefreshPosition();
    }

    private void UpdateLabels()
    {
        TrackTitle.Text = CurrentTrack is { } file ? Path.GetFileNameWithoutExtension(file) : "В категории нет треков";
        TrackPickerButton.IsEnabled = DeleteTrackButton.IsEnabled = CurrentTrack is not null;
        MoveTrackButton.IsEnabled = CurrentTrack is not null && CategoryPicker.Items.Count > 1;
        PlayButton.Content = playing ? "Пауза" : resumable ? "Продолжить" : "Играть";
        PlaybackOrderButton.Content = PlaybackPreference.Shuffle ? "Вперемешку" : "По порядку";
    }

    private void RefreshPosition()
    {
        var duration = player?.NaturalDuration;
        var position = player?.Position ?? TimeSpan.Zero;
        updating = true;
        try
        {
            PositionSlider.IsEnabled = duration is { HasTimeSpan: true };
            PositionSlider.Maximum = PositionSlider.IsEnabled ? Math.Max(1, duration!.Value.TimeSpan.TotalSeconds) : 1;
            if (!PositionSlider.IsMouseCaptureWithin)
                PositionSlider.Value = position.TotalSeconds;
            TrackTime.Text = PositionSlider.IsEnabled
                ? $"{position.ToString(@"mm\:ss")} / {duration!.Value.TimeSpan.ToString(@"mm\:ss")}" : "—";
        }
        finally { updating = false; }
    }

    private string? SetVolume(string argument)
    {
        if (MusicCommand.ReadPercent(argument) is not { } value)
            return "Назови громкость музыки от 0 до 100 процентов.";
        VolumeSlider.Value = value / 100d;
        return null;
    }

    private string? ChangeVolumeBy(double amount)
    {
        VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + amount, 0, 1);
        return null;
    }

    private void ChangeVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (player is not null)
            player.Volume = e.NewValue;
        if (!updating)
            VolumeChanged?.Invoke(e.NewValue);
    }

    private void Seek(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updating && player?.NaturalDuration is { HasTimeSpan: true })
            player.Position = TimeSpan.FromSeconds(e.NewValue);
    }

    private void ChangeCategory(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && CategoryPicker.SelectedItem is Category selected)
            SelectCategory(selected, playing);
    }

    private void TogglePlay(object sender, RoutedEventArgs e)
    {
        string? error = playing ? Pause() : Play();
        if (error is not null)
            TrackTitle.Text = error;
    }
    private void NextTrack(object sender, RoutedEventArgs e) => Move(1);
    private void PreviousTrack(object sender, RoutedEventArgs e) => Move(-1);

    private void OpenTrackPicker(object sender, RoutedEventArgs e)
    {
        TrackFilter.Clear();
        FilterTracks();
        TrackPicker.IsOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => TrackFilter.Focus()));
    }

    private void FilterTracks(object sender, TextChangedEventArgs e) => FilterTracks();

    private void FilterTracks()
    {
        if (TrackChoices is null)
            return;
        string query = TrackFilter.Text.Trim();
        var tracks = LibraryTracks.Where(track => (category?.Folder == libraryFolder || track.Folder.Path == category?.Folder) &&
            track.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        TrackChoices.ItemsSource = tracks;
        TrackChoices.SelectedItem = tracks.FirstOrDefault(track => track.Path == CurrentTrack) ?? tracks.FirstOrDefault();
    }

    private void TrackPickerKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            TrackPicker.IsOpen = false;
            TrackPickerButton.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && TrackFilter.IsKeyboardFocused && TrackChoices.SelectedIndex >= 0)
        {
            TrackChoices.ScrollIntoView(TrackChoices.SelectedItem);
            TrackChoices.UpdateLayout();
            (TrackChoices.ItemContainerGenerator.ContainerFromIndex(TrackChoices.SelectedIndex) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && TrackChoices.SelectedItem is LocalMusicTrack track)
        {
            SelectTrack(track);
            e.Handled = true;
        }
    }

    private void PickTrack(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(TrackChoices, e.OriginalSource as DependencyObject) is ListBoxItem { Content: LocalMusicTrack track })
            SelectTrack(track);
    }

    private void SelectTrack(LocalMusicTrack track)
    {
        TrackPicker.IsOpen = false;
        if (PlayTrack(track, keepCurrentCategory: true) is { } error)
            TrackTitle.Text = error;
    }

    internal string? PlayTrackByName(string query)
    {
        if (AppCommandNames.Normalize(query).Length == 0)
            return "Назови трек из музыкальной библиотеки.";
        var track = MusicTrackMatch.Best(LibraryTracks.Where(track => File.Exists(track.Path)), query, category?.Folder);
        return track is null ? $"Не нашла трек «{query}» в музыкальной библиотеке." : PlayTrack(track);
    }

    internal LocalMusicTrack[] AvailableTracks() => LibraryTracks.Where(track => File.Exists(track.Path)).ToArray();

    internal (LocalMusicTrack? Automatic, LocalMusicTrack[] Suggestions) ResolveTrack(
        IReadOnlyList<LocalMusicTrack> tracks, string query, IReadOnlyDictionary<string, string>? aliases = null) =>
        MusicTrackMatch.Resolve(tracks, query, category?.Folder, aliases);

    internal string? PlayTrack(LocalMusicTrack track, bool keepCurrentCategory = false)
    {
        if (!File.Exists(track.Path))
            return "Трек больше недоступен.";
        var folder = keepCurrentCategory ? category :
            CategoryPicker.Items.OfType<Category>().FirstOrDefault(item => item.Folder == track.Folder.Path);
        if (folder is null)
            return "Категория трека больше недоступна.";
        int selected = Array.IndexOf(folder.Tracks, track.Path);
        if (selected < 0)
            return "Трек больше недоступен.";
        if (folder != category || selected != index)
        {
            shuffledOrder = null;
            CloseTrack();
            updating = true;
            try { CategoryPicker.SelectedItem = folder; }
            finally { updating = false; }
            category = folder;
            index = selected;
        }
        return Play();
    }

    private void DeleteCurrentTrack(object sender, RoutedEventArgs e)
    {
        if (LibraryTracks.FirstOrDefault(track => track.Path == CurrentTrack) is not { } track || Window.GetWindow(this) is not { } owner)
            return;
        try { DeleteTrack(track, owner); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TrackTitle.Text = "Не удалось отправить трек в корзину.";
        }
    }

    private void ChooseTrackDestination(object sender, RoutedEventArgs e)
    {
        if (LibraryTracks.FirstOrDefault(track => track.Path == CurrentTrack) is not { } track)
            return;
        var menu = new ContextMenu { PlacementTarget = MoveTrackButton, Placement = PlacementMode.Bottom, MaxHeight = 270 };
        foreach (var folder in LibraryFolders.Where(folder => folder != track.Folder))
        {
            var item = new MenuItem { Header = folder.Label };
            item.Click += (_, _) =>
            {
                try { EditTrack(track, folder, track.Title); }
                catch (IOException error) { TrackTitle.Text = error.Message; }
                catch (UnauthorizedAccessException) { TrackTitle.Text = "Не удалось перенести трек. Проверь доступ к папке."; }
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OpenMusicSearch(object sender, RoutedEventArgs e) => ShowMusicSearch();

    internal void HideSearch() => searchWindow?.HideForOverlay();

    internal void ShowMusicSearch(string? query = null)
    {
        if (searchWindow is not null)
        {
            searchWindow.Show();
            searchWindow.Activate();
            if (query is not null)
                searchWindow.SetSearchQuery(query);
            return;
        }
        if (OpenSearchSiteAsync is not { } openSearchSite)
            return;
        var window = new MusicSearchWindow(this, openSearchSite);
        if (Window.GetWindow(this) is { IsVisible: true } owner)
            window.Owner = owner;
        searchWindow = window;
        window.Closed += (_, _) => searchWindow = null;
        window.Show();
        if (query is not null)
            window.SetSearchQuery(query);
    }

    public void Dispose()
    {
        searchWindow?.Close();
        CloseTrack();
    }
}
