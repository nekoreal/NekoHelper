using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace NekoHelper.App;

internal partial class ReplayPreviewWindow : Window
{
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly CancellationTokenSource preparation = new();
    private readonly Func<string, bool>? rememberRename;
    private string? previewPath;
    private bool preparing;
    private bool closed;
    private bool playing;
    private bool updatingPosition;

    internal string CurrentFile { get; private set; }

    internal ReplayPreviewWindow(string file, Func<string, bool>? rememberRename, IReadOnlyList<RecordingMarker>? markers = null)
    {
        InitializeComponent();
        CurrentFile = file;
        this.rememberRename = rememberRename;
        ReplayTitle.Text = Path.GetFileNameWithoutExtension(file);
        if (markers is { Count: > 0 })
        {
            Title = "Запись с метками";
            MarkerChoices.ItemsSource = markers;
            MarkerPanel.Visibility = Visibility.Visible;
        }
        RenameButton.Visibility = rememberRename is null ? Visibility.Collapsed : Visibility.Visible;
        clock.Tick += (_, _) => UpdatePosition();
    }

    private async void LoadPreview(object sender, RoutedEventArgs e)
    {
        preparing = true;
        try
        {
            string folder = Directory.CreateTempSubdirectory("NekoHelper-Preview-").FullName;
            previewPath = Path.Combine(folder, "replay.mp4");
            await ReplayFiles.PreparePreviewAsync(CurrentFile, previewPath, preparation.Token);
            if (!closed)
            {
                ReplayMedia.Source = new Uri(previewPath);
                ReplayMedia.Play();
            }
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            if (!closed)
                PreviewStatus.Text = error.Message;
        }
        finally
        {
            preparing = false;
            if (closed)
                CleanupPreview();
            else
                RenameButton.IsEnabled = rememberRename is not null;
        }
    }

    private void MediaOpened(object sender, RoutedEventArgs e)
    {
        if (!ReplayMedia.NaturalDuration.HasTimeSpan)
            return;
        Timeline.Maximum = ReplayMedia.NaturalDuration.TimeSpan.TotalSeconds;
        Timeline.IsEnabled = PlayButton.IsEnabled = MarkerPanel.IsEnabled = true;
        SetPlaying(true);
        UpdatePosition();
        PreviewStatus.Text = "";
    }

    private void SeekMarker(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RecordingMarker marker } || !Timeline.IsEnabled)
            return;
        ReplayMedia.Position = TimeSpan.FromSeconds(Math.Clamp(marker.Position.TotalSeconds, 0, Timeline.Maximum));
        ReplayMedia.Play();
        SetPlaying(true);
        UpdatePosition();
    }

    private void MediaEnded(object sender, RoutedEventArgs e)
    {
        SetPlaying(false);
        UpdatePosition();
    }

    private void MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        SetPlaying(false);
        Timeline.IsEnabled = PlayButton.IsEnabled = MarkerPanel.IsEnabled = false;
        PreviewStatus.Text = "Windows не смогла воспроизвести видео. Файл можно открыть через папку записей.";
    }

    private void SetPlaying(bool value)
    {
        playing = value;
        PlayButton.Content = value ? "Пауза" : "Играть";
        if (value)
            clock.Start();
        else
            clock.Stop();
    }

    private void TogglePlayback(object sender, RoutedEventArgs e)
    {
        if (!PlayButton.IsEnabled)
            return;
        if (playing)
            ReplayMedia.Pause();
        else
        {
            if (Timeline.Maximum - ReplayMedia.Position.TotalSeconds < .2)
                ReplayMedia.Position = TimeSpan.Zero;
            ReplayMedia.Play();
        }
        SetPlaying(!playing);
    }

    private void UpdatePosition()
    {
        if (!Timeline.IsMouseCaptureWithin)
        {
            updatingPosition = true;
            Timeline.Value = ReplayMedia.Position.TotalSeconds;
            updatingPosition = false;
        }
        SetTimeLabel();
    }

    private void Seek(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updatingPosition && Timeline.IsEnabled)
        {
            ReplayMedia.Position = TimeSpan.FromSeconds(e.NewValue);
            SetTimeLabel();
        }
    }

    private void SetTimeLabel() =>
        TimeLabel.Text = $"{FormatTime(Timeline.Value)} / {FormatTime(Timeline.Maximum)}";

    private static string FormatTime(double seconds)
    {
        TimeSpan time = TimeSpan.FromSeconds(seconds);
        return time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
    }

    private void ShowRename(object sender, RoutedEventArgs e)
    {
        NameInput.Text = Path.GetFileNameWithoutExtension(CurrentFile);
        RenameRow.Visibility = Visibility.Visible;
        NameInput.Focus();
        NameInput.SelectAll();
    }

    private void SaveName(object sender, RoutedEventArgs e)
    {
        try
        {
            CurrentFile = ReplayFiles.Rename(CurrentFile, NameInput.Text);
            ReplayTitle.Text = Path.GetFileNameWithoutExtension(CurrentFile);
            RenameRow.Visibility = Visibility.Collapsed;
            PreviewStatus.Text = rememberRename?.Invoke(Path.GetFileName(CurrentFile)) == true ? "Имя сохранено." :
                "Файл переименован. Не удалось записать новое имя в настройки.";
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            PreviewStatus.Text = error.Message;
        }
    }

    private void RevealFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.GetDirectoryName(CurrentFile)!) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            PreviewStatus.Text = "Не удалось открыть папку записей.";
        }
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (RenameRow.Visibility == Visibility.Visible)
                RenameRow.Visibility = Visibility.Collapsed;
            else
                Close();
        }
        else if (e.Key == Key.Enter && NameInput.IsKeyboardFocused)
            SaveName(sender, e);
        else
            return;
        e.Handled = true;
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        preparation.Cancel();
        clock.Stop();
        ReplayMedia.Close();
        ReplayMedia.Source = null;
        if (!preparing)
            CleanupPreview();
        base.OnClosed(e);
    }

    private void CleanupPreview()
    {
        preparation.Dispose();
        if (previewPath is not { } path)
            return;
        try
        {
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error.Message);
        }
    }
}
