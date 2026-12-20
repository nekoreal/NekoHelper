using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace NekoHelper.App;

public partial class MainWindow
{
    private ScreenRecording? recording;
    private Task? recordingStop;
    private RecordingAudioInput[] audioInputs = [];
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
            foreach (var input in inputs)
                input.Enabled = settings.RecordingAudioInputs?.Contains(input.Id) == true;
            audioInputs = inputs;
            RecordingAudioInputs.ItemsSource = inputs;
            audioInputsLoaded = true;
            RecordingAudioStatus.Text = inputs.Length == 0
                ? "Аудиовходы не найдены."
                : "Отметь нужные входы. Без отметок сохраняется только видео.";
            UpdateRecordingEstimate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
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
        if (sender is CheckBox { DataContext: RecordingAudioInput input } checkBox)
            input.Enabled = checkBox.IsChecked == true;
        settings = settings with { RecordingAudioInputs = SelectedRecordingAudio() };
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

    private string[] SelectedRecordingAudio() =>
        audioInputs.Where(input => input.Enabled).Select(input => input.Id).ToArray();

    private void UpdateRecordingEstimate()
    {
        if (RecordingQuality.SelectedItem is RecordingPreset preset)
        {
            int audioKbps = audioInputs.Any(input => input.Enabled) ? ScreenRecording.AudioKbps : 0;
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
            using var session = ScreenRecording.Start(selected, preset, SelectedRecordingAudio());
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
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
