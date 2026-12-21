using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace NekoHelper.App;

public partial class MainWindow
{
    private void AddRecordingMarkerButtonClick(object sender, RoutedEventArgs e)
    {
        if (AddRecordingMarker("") is { } error)
            RecordingStatus.Text = error;
    }

    private string? AddRecordingMarker(string label)
    {
        label = label.Trim();
        if (label.Length > 160)
            return "Название метки может содержать до 160 символов.";
        if (recordingStop is not null || recording?.AddMarker(label) is not { } marker)
            return "Сначала начни запись, чтобы отметить момент.";

        RecordingStatus.Text = $"Идёт запись · {marker.Display}";
        return null;
    }

    private async void ShowRecordingMarkersButton(object sender, RoutedEventArgs e)
    {
        if (await ShowRecordingMarkersAsync() is { } error)
            RecordingStatus.Text = error;
    }

    private async Task<string?> ShowRecordingMarkersAsync()
    {
        try
        {
            string folder = ScreenRecording.Folder;
            var videos = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "Nika-*.markers.json")
                .Select(path => new FileInfo(path[..^".markers.json".Length] + ".mkv"))
                .Where(file => file.Exists && file.Length > 0)
                .OrderByDescending(file => file.LastWriteTimeUtc).ToArray() : [];
            if (videos.Length == 0)
                return "Сохранённых записей с метками пока нет.";
            var selected = await ChooseAsync(videos, file => Path.GetFileNameWithoutExtension(file.Name),
                file => file.LastWriteTime.ToString("g"), videos.Length > 1 ? "Выбрать запись с метками" : null);
            if (selected is null || scenarioLifetime.IsCancellationRequested)
                return null;

            var markers = RecordingMarker.Load(selected.FullName);
            if (markers.Length == 0)
                return "В этой записи нет меток.";
            if (replayPreview is { } current && current.CurrentFile.Equals(selected.FullName, StringComparison.OrdinalIgnoreCase))
            {
                current.Activate();
                return null;
            }
            replayPreview?.Close();
            var preview = new ReplayPreviewWindow(selected.FullName, null, markers);
            preview.Closed += (_, _) => replayPreview = null;
            replayPreview = preview;
            preview.Show();
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or Win32Exception)
        {
            return "Не удалось открыть метки сохранённой записи.";
        }
    }
}
