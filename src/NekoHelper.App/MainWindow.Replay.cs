using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace NekoHelper.App;

public partial class MainWindow
{
    private InstantReplay? replay;
    private ReplayPreviewWindow? replayPreview;
    private ScreenRecording? replayCapture;
    private Task? replayStop;
    private Task? replayObservation;
    private Task<string>? replayExport;
    private readonly DispatcherTimer replayTrim = new() { Interval = TimeSpan.FromSeconds(2) };

    private void InitializeReplay()
    {
        ReplayMinutesInput.Value = Math.Clamp(settings.ReplayMinutes, 1, 10);
        replayTrim.Tick += (_, _) =>
        {
            if (replayExport is null)
                TrimReplay(announceReady: true);
        };
    }

    private void TrimReplay(bool announceReady = false)
    {
        try
        {
            if (replay is not { } buffer)
                return;
            buffer.Trim();
            if (replayStop is null && !ReplaySaveButton.IsEnabled && buffer.HasCompletedSegment)
            {
                ReplaySaveButton.IsEnabled = true;
                if (announceReady)
                    ReplayStatus.Text = "Повтор готов к сохранению.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReplayStatus.Text = $"Не удалось очистить буфер. {ex.Message}";
            SetReplay(false);
        }
    }

    private void ReplayMinutesChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded)
            return;
        settings = settings with { ReplayMinutes = (int)e.NewValue };
        ScheduleRecordingSettingsSave();
    }

    private void ToggleReplayButton(object sender, RoutedEventArgs e) => SetReplay(replayCapture is null);
    private async void SaveReplayButton(object sender, RoutedEventArgs e) => await SaveReplayAsync("");

    private string? SetReplay(bool enabled)
    {
        if (enabled)
            qwenPreparation?.Cancel();
        if (!enabled)
        {
            if (replayCapture is { } active && replayStop is null)
            {
                ReplayToggleButton.IsEnabled = ReplaySaveButton.IsEnabled = false;
                replayStop = active.StopAsync();
                UpdateAvatarCaptureIndicators();
            }
            return null;
        }
        if (replayCapture is not null)
            return null;
        try
        {
            replay = new InstantReplay(settings.ReplayMinutes);
            replayCapture = StartCapture(replay.Folder);
            UpdateAvatarCaptureIndicators();
            ReplayToggleButton.Content = "Выключить повтор";
            ReplayMinutesInput.IsEnabled = false;
            ReplaySaveButton.IsEnabled = false;
            ReplayStatus.Text = "Набираю буфер повтора…";
            replayTrim.Start();
            replayObservation = ObserveReplayAsync(replayCapture, replay);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or COMException)
        {
            CleanupReplay(replay);
            replay = null;
            ReplayStatus.Text = ex.Message;
            return ex.Message;
        }
    }

    private async Task ObserveReplayAsync(ScreenRecording capture, InstantReplay buffer)
    {
        using (capture)
        try
        {
            string? error = await capture.WaitAsync();
            if (replayStop is not null)
                await replayStop;
            replayTrim.Stop();
            ReplaySaveButton.IsEnabled = false;
            replayStop = Task.CompletedTask;
            UpdateAvatarCaptureIndicators();
            ReplayStatus.Text = error is null ? "Буфер повтора выключен." : $"Ошибка повтора · {error}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or COMException)
        {
            ReplayStatus.Text = $"Ошибка повтора · {ex.Message}";
        }
        finally
        {
            replayTrim.Stop();
            replayStop ??= Task.CompletedTask;
            ReplaySaveButton.IsEnabled = false;
            if (replayExport is { } export)
            {
                try { await export; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
                    or InvalidOperationException or OperationCanceledException) { }
            }
            CleanupReplay(buffer);
            replayCapture = null;
            replay = null;
            replayStop = null;
            UpdateAvatarCaptureIndicators();
            ReplayMinutesInput.IsEnabled = ReplayToggleButton.IsEnabled = true;
            ReplaySaveButton.IsEnabled = false;
            ReplayToggleButton.Content = "Включить повтор";
        }
    }

    private async Task<string?> SaveReplayAsync(string argument)
    {
        string? error = null;
        if (InstantReplay.ParseDuration(argument) is not { } seconds)
            error = "Укажи время повтора, например «30 секунд» или «2 минуты».";
        else if (replay is null || replayStop is not null)
            error = "Сначала включи мгновенный повтор.";
        else if (replayExport is not null)
            return "Повтор уже сохраняется.";
        else
        {
            ReplaySaveButton.IsEnabled = false;
            ReplayStatus.Text = "Сохраняю повтор…";
            try
            {
                replayExport = replay.SaveAsync(seconds, scenarioLifetime.Token);
                string file = await replayExport;
                ReplayStatus.Text = $"Сохранено · {Path.GetFileName(file)}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
            {
                error = ex.Message;
            }
            catch (OperationCanceledException) when (scenarioLifetime.IsCancellationRequested) { }
            finally
            {
                replayExport = null;
                if (replayCapture is not null && replayStop is null)
                    TrimReplay();
            }
        }
        if (error is not null)
            ReplayStatus.Text = error;
        return error;
    }

    private void OpenLastReplayButton(object sender, RoutedEventArgs e)
    {
        if (OpenLastReplay() is { } error)
            ReplayStatus.Text = error;
    }

    private void ManageLastReplayButton(object sender, RoutedEventArgs e)
    {
        if (OpenLastReplay(inOverlay: true) is { } error)
            ReplayStatus.Text = error;
    }

    private string? OpenLastReplay(bool inOverlay = false)
    {
        try
        {
            string? file = ReplayFiles.FindLatest(ScreenRecording.Folder, settings.LastRenamedReplay);
            if (file is null)
                return "Сохранённых повторов пока нет. Сначала скажи «Сохрани повтор».";
            if (!inOverlay)
            {
                replayPreview?.Close();
                using var player = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
                return null;
            }
            if (replayPreview is { } existing && existing.CurrentFile.Equals(file, StringComparison.OrdinalIgnoreCase))
            {
                existing.Activate();
                return null;
            }
            replayPreview?.Close();
            var preview = new ReplayPreviewWindow(file, name =>
            {
                settings = settings with { LastRenamedReplay = name };
                return SaveSettings();
            });
            preview.Closed += (_, _) => replayPreview = null;
            replayPreview = preview;
            preview.Show();
            return null;
        }
        catch (Win32Exception)
        {
            return "Windows не смогла открыть повтор в плеере по умолчанию.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "Не удалось открыть сохранённый повтор.";
        }
    }

    private void CloseReplay()
    {
        replayPreview?.Close();
        replayTrim.Stop();
        if (replayCapture is { } capture)
            (replayStop ??= capture.StopAsync()).GetAwaiter().GetResult();
        if (replayExport is { } export)
        {
            try { export.GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
                or InvalidOperationException or OperationCanceledException) { }
        }
        CleanupReplay(replay);
    }

    private static void CleanupReplay(InstantReplay? buffer)
    {
        try { buffer?.Cleanup(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
