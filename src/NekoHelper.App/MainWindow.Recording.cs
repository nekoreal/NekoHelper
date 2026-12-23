using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace NekoHelper.App;

public partial class MainWindow
{
    private ScreenRecording? recording;
    private Task? recordingStop;
    private RecordingApplication[] recordingApps = [];
    private static readonly RecordingAudioInput NoMicrophone = new("Без микрофона", null);
    private bool loadingAudioInputs;
    private bool audioInputsLoaded;

    private void InitializeRecording()
    {
        var levels = AppLevels();
        foreach (var (name, level) in levels.ToArray())
        {
            string key = RecordingApplication.KeyFor(name);
            if (StringComparer.OrdinalIgnoreCase.Equals(key, name))
                continue;
            levels.TryAdd(key, level);
            levels.Remove(name);
        }
        settings = settings with
        {
            RecordingApplications = settings.RecordingApplications?.Select(RecordingApplication.KeyFor)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            RecordingAppLevels = levels
        };
        RecordingCursor.IsChecked = settings.CaptureRecordingCursor;
        RecordingSeparateAudio.IsChecked = settings.SeparateRecordingAudioTracks;
        RecordingFrameRate.ItemsSource = new[] { 30, 60 };
        RecordingFrameRate.SelectedItem = settings.RecordingFramesPerSecond == 60 ? 60 : 30;
        RecordingCodecInput.ItemsSource = RecordingCodec.All;
        RecordingCodecInput.SelectedItem = RecordingCodec.All.FirstOrDefault(codec => codec.Encoder == settings.RecordingCodec)
            ?? RecordingCodec.All[0];
        RecordingQuality.ItemsSource = RecordingPreset.All;
        RecordingQuality.SelectedIndex = Math.Clamp(settings.RecordingQuality, 0, RecordingPreset.All.Length - 1);
        RecordingMicrophoneLevel.Value = RecordingMix.Clamp(settings.RecordingMicrophoneLevel);
        RecordingAppLevel.Value = RecordingMix.Clamp(settings.RecordingAppLevel);
        RecordingStatus.Text = "Формат записи · MKV";
        UpdateRecordingAppSummary();
    }

    private void RefreshRecordingSources(object sender, RoutedEventArgs e)
    {
        if (RecordingSource is null || recording is not null)
            return;
        var previous = RecordingSource.SelectedItem as RecordingSource;
        var sources = NekoHelper.App.RecordingSource.Available();
        RecordingSource.ItemsSource = sources;
        RecordingSource.SelectedItem = sources.FirstOrDefault(source => source.Id == previous?.Id)
            ?? sources.FirstOrDefault();
        if (!audioInputsLoaded)
            RefreshRecordingAudio(sender, e);
    }

    private async void RefreshRecordingAudio(object sender, RoutedEventArgs e)
    {
        if (loadingAudioInputs || recording is not null)
            return;
        loadingAudioInputs = true;
        StartRecordingButton.IsEnabled = false;
        try
        {
            RecordingAudioStatus.Text = "Обновляю список аудиовходов…";
            var inputs = await ScreenRecording.FindAudioInputsAsync();
            RecordingMicrophone.ItemsSource = new[] { NoMicrophone }.Concat(inputs);
            RecordingMicrophone.SelectedItem = inputs.FirstOrDefault(input =>
                settings.RecordingAudioInputs?.Contains(input.Id) == true) ?? NoMicrophone;
            RefreshRecordingApps();
            audioInputsLoaded = true;
            RecordingAudioStatus.Text = !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)
                ? "Для выбора приложений нужна Windows сборки 20348 или новее."
                : recordingApps.Length == 0 ? "Открой нужное приложение и обнови список." : "";
            UpdateRecordingEstimate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or COMException)
        {
            RecordingAudioStatus.Text = ex.Message;
        }
        finally
        {
            loadingAudioInputs = false;
            StartRecordingButton.IsEnabled = true;
        }
    }

    private RecordingAppSelection CurrentRecordingAppSelection() =>
        new(settings.RecordingAllApplications, settings.RecordingApplications ?? []);

    private void RefreshRecordingApps()
    {
        var selection = CurrentRecordingAppSelection();
        var levels = AppLevels();
        recordingApps = RecordingApplication.Find();
        foreach (var app in recordingApps)
        {
            app.Enabled = selection.Includes(app.Name);
            app.Level = RecordingMix.Clamp(levels.GetValueOrDefault(app.Name, 100));
        }
        RecordingAppList.ItemsSource = recordingApps;
    }

    private void ToggleRecordingAppPicker(object sender, RoutedEventArgs e)
    {
        if (RecordingAppPicker.IsOpen)
        {
            RecordingAppPicker.IsOpen = false;
            return;
        }
        try
        {
            RefreshRecordingApps();
            const double gap = 4;
            const double preferredHeight = 310;
            var top = RecordingAppButton.PointToScreen(new Point(0, 0));
            var bottom = RecordingAppButton.PointToScreen(new Point(0, RecordingAppButton.ActualHeight));
            var workArea = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)top.X, (int)top.Y)).WorkingArea;
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(RecordingAppButton).DpiScaleY;
            var below = (workArea.Bottom - bottom.Y) / scale;
            var above = (top.Y - workArea.Top) / scale;
            var openAbove = below < preferredHeight + gap && above > below;

            RecordingAppPicker.PlacementTarget = RecordingAppButton;
            RecordingAppPicker.Placement = openAbove ? PlacementMode.Top : PlacementMode.Bottom;
            RecordingAppPicker.VerticalOffset = openAbove ? -gap : gap;
            RecordingAppPickerSurface.Width = RecordingAppButton.ActualWidth;
            RecordingAppPickerSurface.MaxHeight = Math.Max(0, Math.Min(preferredHeight, (openAbove ? above : below) - gap));
            RecordingAppPicker.IsOpen = true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            RecordingAppButton.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            RecordingAudioStatus.Text = ex.Message;
        }
    }

    private void RecordingSettingsScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) && e.VerticalChange != 0 && RecordingAppPicker is { IsOpen: true })
            RecordingAppPicker.IsOpen = false;
    }

    private void RecordingAudioChanged(object sender, RoutedEventArgs e)
    {
        if (loadingAudioInputs)
            return;
        if (sender is CheckBox { DataContext: RecordingApplication app } checkBox)
            app.Enabled = checkBox.IsChecked == true;
        SaveRecordingAudio();
    }

    private Dictionary<string, int> AppLevels() => settings.RecordingAppLevels is { } levels
        ? new Dictionary<string, int>(levels, StringComparer.OrdinalIgnoreCase)
        : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    private void RecordingLevelsChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded)
            return;
        settings = settings with
        {
            RecordingMicrophoneLevel = (int)RecordingMicrophoneLevel.Value,
            RecordingAppLevel = (int)RecordingAppLevel.Value
        };
        ScheduleRecordingSettingsSave();
    }

    private void RecordingAppLevelChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (sender is not Slider { DataContext: RecordingApplication app } || app.Level == (int)e.NewValue)
            return;
        app.Level = (int)e.NewValue;
        var levels = AppLevels();
        if (app.Level == 100)
            levels.Remove(app.Name);
        else
            levels[app.Name] = app.Level;
        settings = settings with { RecordingAppLevels = levels };
        ScheduleRecordingSettingsSave();
    }

    private void ScheduleRecordingSettingsSave()
    {
        musicSaveTimer.Stop();
        musicSaveTimer.Start();
    }

    private void EnableAllRecordingApps(object sender, RoutedEventArgs e) => SetRecordingApps(true);
    private void DisableAllRecordingApps(object sender, RoutedEventArgs e) => SetRecordingApps(false);

    private void SetRecordingApps(bool enabled)
    {
        if (loadingAudioInputs)
            return;
        foreach (var app in recordingApps)
            app.Enabled = enabled;
        settings = settings with { RecordingAllApplications = enabled, RecordingApplications = [] };
        RecordingAppList.Items.Refresh();
        SaveRecordingAudio();
    }

    private void SaveRecordingAudio()
    {
        var visibleNames = recordingApps.Select(app => app.Name);
        var overrides = recordingApps.Where(app => app.Enabled != settings.RecordingAllApplications)
            .Select(app => app.Name);
        settings = settings with
        {
            RecordingAudioInputs = SelectedMicrophone is { } microphone ? [microphone] : [],
            RecordingApplications = [.. (settings.RecordingApplications ?? []).Except(visibleNames,
                StringComparer.OrdinalIgnoreCase), .. overrides]
        };
        SaveSettings();
        UpdateRecordingAppSummary();
        UpdateRecordingEstimate();
    }

    private void UpdateRecordingAppSummary()
    {
        var selection = CurrentRecordingAppSelection();
        RecordingAppSummary.Text = (selection.EnabledByDefault, selection.OverrideCount) switch
        {
            (true, 0) => "Все приложения",
            (true, var count) => $"Все приложения · исключено: {count}",
            (false, 0) => "Без звука приложений",
            (false, var count) => $"Выбрано приложений: {count}"
        };
    }

    private RecordingCodec SelectedRecordingCodec => RecordingCodecInput.SelectedItem as RecordingCodec ?? RecordingCodec.All[0];

    private void RecordingCodecChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        settings = settings with { RecordingCodec = SelectedRecordingCodec.Encoder };
        ScheduleRecordingSettingsSave();
    }

    private int SelectedFrameRate => RecordingFrameRate.SelectedItem is 60 ? 60 : 30;

    private void RecordingFrameRateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        settings = settings with { RecordingFramesPerSecond = SelectedFrameRate };
        ScheduleRecordingSettingsSave();
    }

    private void RecordingSeparateAudioChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        settings = settings with { SeparateRecordingAudioTracks = RecordingSeparateAudio.IsChecked == true };
        UpdateRecordingEstimate();
        SaveSettings();
    }

    private void RecordingCursorChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        settings = settings with { CaptureRecordingCursor = RecordingCursor.IsChecked == true };
        ScheduleRecordingSettingsSave();
    }

    private void RecordingQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecordingQuality.SelectedItem is not RecordingPreset)
            return;
        UpdateRecordingEstimate();
        if (IsLoaded)
        {
            settings = settings with { RecordingQuality = RecordingQuality.SelectedIndex };
            SaveSettings();
        }
    }

    private string? SelectedMicrophone => (RecordingMicrophone?.SelectedItem as RecordingAudioInput)?.Id;

    private void UpdateRecordingEstimate()
    {
        if (RecordingQuality.SelectedItem is RecordingPreset preset)
        {
            var selection = CurrentRecordingAppSelection();
            int sources = SelectedMicrophone is null ? 0 : 1;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) &&
                (selection.EnabledByDefault || selection.OverrideCount > 0))
                sources += ProcessRecordingAudio.TrackCount;
            int audioTracks = sources == 0 ? 0 : settings.SeparateRecordingAudioTracks ? sources + 1 : 1;
            int audioKbps = audioTracks * ScreenRecording.AudioKbps;
            RecordingEstimate.Text = $"Около {(preset.VideoKbps + audioKbps) * 60 / 8000.0:0.#} МБ за минуту";
        }
    }

    private void StartRecording(object sender, RoutedEventArgs e) => SetRecording(true);
    private void StopRecording(object sender, RoutedEventArgs e) => SetRecording(false);

    private RecordingSource SelectedRecordingSource()
    {
        if (RecordingSource.SelectedItem is RecordingSource selected)
            return selected;
        var available = NekoHelper.App.RecordingSource.Available();
        RecordingSource.ItemsSource = available;
        RecordingSource.SelectedIndex = 0;
        return available.FirstOrDefault() ?? throw new InvalidOperationException("Выбери монитор или окно.");
    }

    private ScreenRecording StartCapture(string? replayFolder = null)
    {
        if (loadingAudioInputs)
            throw new InvalidOperationException("Подожди, пока обновятся аудиовходы.");
        var preset = RecordingQuality.SelectedItem as RecordingPreset ?? RecordingPreset.All[1];
        string? microphone = audioInputsLoaded ? SelectedMicrophone : settings.RecordingAudioInputs?.FirstOrDefault();
        var mix = new RecordingMix(settings.RecordingMicrophoneLevel, settings.RecordingAppLevel, AppLevels());
        return ScreenRecording.Start(SelectedRecordingSource(), preset, SelectedRecordingCodec,
            microphone, CurrentRecordingAppSelection(),
            replayFolder, mix, settings.CaptureRecordingCursor, SelectedFrameRate, settings.SeparateRecordingAudioTracks);
    }

    private string? SetRecording(bool enabled)
    {
        if (enabled)
            qwenPreparation?.Cancel();
        if (!enabled)
        {
            if (recording is { } active)
            {
                StopRecordingButton.IsEnabled = AddRecordingMarkerButton.IsEnabled = false;
                RecordingStatus.Text = "Сохраняю запись…";
                recordingStop ??= active.StopAsync();
                UpdateAvatarCaptureIndicators();
            }
            return null;
        }
        if (recording is not null)
            return null;
        try
        {
            RecordingAppPicker.IsOpen = false;
            var session = StartCapture();
            recording = session;
            UpdateAvatarCaptureIndicators();
            StartRecordingButton.IsEnabled = RecordingOptions.IsEnabled = false;
            StopRecordingButton.IsEnabled = AddRecordingMarkerButton.IsEnabled = true;
            RecordingStatus.Text = $"Идёт запись · {SelectedRecordingSource().Label}";
            _ = ObserveRecordingAsync(session);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or COMException)
        {
            RecordingStatus.Text = ex.Message;
            return ex.Message;
        }
    }

    private async Task ObserveRecordingAsync(ScreenRecording session)
    {
        using (session)
        try
        {
            string? error = await session.WaitAsync();
            if (recordingStop is { } stop)
                await stop;
            RecordingStatus.Text = error is null
                ? $"Сохранено · {Path.GetFileName(session.FilePath)}"
                : File.Exists(session.FilePath) ? $"Сохранено с предупреждением · {error}" : $"Ошибка записи · {error}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or COMException)
        {
            RecordingStatus.Text = ex.Message;
        }
        finally
        {
            recording = null;
            recordingStop = null;
            UpdateAvatarCaptureIndicators();
            StartRecordingButton.IsEnabled = RecordingOptions.IsEnabled = true;
            StopRecordingButton.IsEnabled = AddRecordingMarkerButton.IsEnabled = false;
        }
    }

    private void OpenLastRecording(object sender, RoutedEventArgs e)
    {
        try
        {
            string folder = ScreenRecording.Folder;
            var latest = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "Nika-*.mkv")
                .Select(path => new FileInfo(path))
                .Where(file => !file.Name.StartsWith("Nika-Replay-", StringComparison.OrdinalIgnoreCase) &&
                    !file.Name.EndsWith(".partial.mkv", StringComparison.OrdinalIgnoreCase) && file.Exists && file.Length > 0)
                .OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault() : null;
            if (latest is null)
            {
                RecordingStatus.Text = "Сохранённых записей пока нет.";
                return;
            }
            Process.Start(new ProcessStartInfo(latest.FullName) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            RecordingStatus.Text = ex.Message;
        }
    }

    private void OpenRecordingsFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ScreenRecording.Folder);
            Process.Start(new ProcessStartInfo(ScreenRecording.Folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            RecordingStatus.Text = ex.Message;
        }
    }
}
