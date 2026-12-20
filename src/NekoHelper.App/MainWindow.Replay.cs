using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace NekoHelper.App;

public partial class MainWindow
{
    private InstantReplay? replay;
    private ScreenRecording? replayCapture;
    private Task? replayStop;
    private Task<string>? replayExport;
    private readonly DispatcherTimer replayTrim = new() { Interval = TimeSpan.FromSeconds(2) };

    private void InitializeReplay()
    {
        ReplayMinutesInput.Value = Math.Clamp(settings.ReplayMinutes, 1, 10);
        replayTrim.Tick += (_, _) =>
        {
            if (replayExport is null)
                TrimReplay();
        };
    }

    private void TrimReplay()
    {
        try { replay?.Trim(); }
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
        if (!enabled)
        {
            if (replayCapture is { } active && replayStop is null)
            {
                ReplayToggleButton.IsEnabled = ReplaySaveButton.IsEnabled = false;
                replayStop = active.StopAsync();
            }
            return null;
        }
        if (replayCapture is not null)
            return null;
        try
        {
            replay = new InstantReplay(settings.ReplayMinutes);
            replayCapture = StartCapture(replay.Folder);
            ReplayToggleButton.Content = "Выключить повтор";
            ReplayMinutesInput.IsEnabled = false;
            ReplaySaveButton.IsEnabled = true;
            ReplayStatus.Text = "Буфер повтора включён.";
            replayTrim.Start();
            _ = ObserveReplayAsync(replayCapture, replay);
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
            string? error = await capture.WaitAsync(segmented: true);
            if (replayStop is not null)
                await replayStop;
            replayTrim.Stop();
            ReplaySaveButton.IsEnabled = false;
            replayStop = Task.CompletedTask;
            if (replayExport is { } export)
            {
                try { await export; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
                    or InvalidOperationException or OperationCanceledException) { }
            }
            ReplayStatus.Text = error is null ? "Буфер повтора выключен." : $"Ошибка повтора · {error}";
        }
        finally
        {
            CleanupReplay(buffer);
            replayCapture = null;
            replay = null;
            replayStop = null;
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
                ReplaySaveButton.IsEnabled = replayCapture is not null && replayStop is null;
                if (ReplaySaveButton.IsEnabled)
                    TrimReplay();
            }
        }
        if (error is not null)
            ReplayStatus.Text = error;
        return error;
    }

    private void CloseReplay()
    {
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
