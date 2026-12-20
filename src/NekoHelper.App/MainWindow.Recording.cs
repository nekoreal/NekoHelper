using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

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
        RecordingQuality.ItemsSource = RecordingPreset.All;
        RecordingQuality.SelectedIndex = Math.Clamp(settings.RecordingQuality, 0, RecordingPreset.All.Length - 1);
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
        recordingApps = RecordingApplication.Find();
        foreach (var app in recordingApps)
            app.Enabled = selection.Includes(app.Name);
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
            RecordingAppPicker.IsOpen = true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            RecordingAudioStatus.Text = ex.Message;
        }
    }

    private void RecordingAudioChanged(object sender, RoutedEventArgs e)
    {
        if (loadingAudioInputs)
            return;
        if (sender is CheckBox { DataContext: RecordingApplication app } checkBox)
            app.Enabled = checkBox.IsChecked == true;
        SaveRecordingAudio();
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
            int audioKbps = SelectedMicrophone is not null || selection.EnabledByDefault || selection.OverrideCount > 0
                ? ScreenRecording.AudioKbps : 0;
            RecordingEstimate.Text = $"Около {(preset.VideoKbps + audioKbps) * 60 / 8000.0:0.#} МБ за минуту";
        }
    }

    private async void StartRecording(object sender, RoutedEventArgs e)
    {
        if (recording is not null || loadingAudioInputs || RecordingQuality.SelectedItem is not RecordingPreset preset)
            return;
        if (RecordingSource.SelectedItem is not RecordingSource selected)
        {
            RecordingStatus.Text = "Выбери монитор или окно.";
            return;
        }

        try
        {
            RecordingAppPicker.IsOpen = false;
            using var session = ScreenRecording.Start(selected, preset, SelectedMicrophone, CurrentRecordingAppSelection());
            recording = session;
            StartRecordingButton.IsEnabled = RecordingOptions.IsEnabled = false;
            StopRecordingButton.IsEnabled = true;
            RecordingStatus.Text = $"Идёт запись · {selected.Label}";
            string? error = await session.WaitAsync();
            if (recordingStop is { } stop)
                await stop;
            RecordingStatus.Text = error is null
                ? $"Сохранено · {Path.GetFileName(session.FilePath)}"
                : $"Ошибка записи · {error}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or COMException)
        {
            RecordingStatus.Text = ex.Message;
        }
        finally
        {
            recording = null;
            recordingStop = null;
            StartRecordingButton.IsEnabled = RecordingOptions.IsEnabled = true;
            StopRecordingButton.IsEnabled = false;
        }
    }

    private void StopRecording(object sender, RoutedEventArgs e)
    {
        StopRecordingButton.IsEnabled = false;
        RecordingStatus.Text = "Сохраняю запись…";
        recordingStop ??= recording?.StopAsync();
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
