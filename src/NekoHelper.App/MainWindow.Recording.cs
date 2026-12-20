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
            recordingApps = RecordingApplication.Find();
            foreach (var app in recordingApps)
                app.Enabled = settings.RecordingApplications?.Contains(app.Name, StringComparer.OrdinalIgnoreCase) == true;
            RecordingAppList.ItemsSource = recordingApps;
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
        if (!enabled)
            settings = settings with { RecordingApplications = [] };
        RecordingAppList.Items.Refresh();
        SaveRecordingAudio();
    }

    private void SaveRecordingAudio()
    {
        var visibleNames = recordingApps.Select(app => app.Name);
        var enabledNames = recordingApps.Where(app => app.Enabled).Select(app => app.Name);
        settings = settings with
        {
            RecordingAudioInputs = SelectedMicrophone is { } microphone ? [microphone] : [],
            RecordingApplications = [.. (settings.RecordingApplications ?? []).Except(visibleNames,
                StringComparer.OrdinalIgnoreCase), .. enabledNames]
        };
        SaveSettings();
        UpdateRecordingEstimate();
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
            int audioKbps = SelectedMicrophone is not null || recordingApps.Any(app => app.Enabled)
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
            var enabled = recordingApps.Where(app => app.Enabled).Select(app => app.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            int[] processIds = enabled.Count == 0 ? [] : RecordingApplication.Find()
                .Where(app => enabled.Contains(app.Name)).SelectMany(app => app.ProcessIds).Distinct().ToArray();
            using var session = ScreenRecording.Start(selected, preset, SelectedMicrophone, processIds);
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
