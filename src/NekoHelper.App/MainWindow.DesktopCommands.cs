using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Windows.Media;
using Windows.Media.Control;

namespace NekoHelper.App;

public partial class MainWindow
{
    private sealed record DesktopCommand(StepKind Kind, string Phrase, params string[] Aliases);

    private static IReadOnlyList<DesktopCommand> DesktopCommands { get; } =
    [
        new(StepKind.ShutdownComputer, "выключи компьютер", "выключи пк", "выключи комп", "выключить компьютер"),
        new(StepKind.CancelShutdown, "отмени выключение", "отмени выключение компьютера"),
        new(StepKind.MinimizeAllWindows, "сверни все окна", "свернуть все окна"),
        new(StepKind.MinimizeFocusedWindow, "сверни активное окно", "сверни текущее окно", "сверни окно"),
        new(StepKind.CloseFocusedWindow, "закрой активное окно", "закрой текущее окно", "закрой окно", "закрой активное приложение"),
        new(StepKind.PauseVideo, "поставь видео на паузу", "пауза видео", "останови видео"),
        new(StepKind.ResumeVideo, "продолжи видео", "воспроизведи видео", "сними видео с паузы", "включи видео"),
        new(StepKind.ToggleVideo, "переключи воспроизведение видео", "переключи видео")
    ];

    private sealed record FocusedWindow(nint Handle, uint ProcessId);
    private FocusedWindow? requestWindowTarget;
    private readonly AsyncLocal<(bool IsRequest, FocusedWindow? Target)> focusedCommandWindow = new();

    private static (DesktopCommand Command, string Argument)? MatchDesktopCommand(string input)
    {
        string normalized = CommandText.PhraseKey(input);
        foreach (var command in DesktopCommands)
        {
            foreach (string phrase in command.Aliases.Prepend(command.Phrase))
            {
                if (normalized == phrase)
                    return (command, "");
                if (command.Kind == StepKind.ShutdownComputer && CommandText.TryPhrase(input, phrase, out string tail) &&
                    CommandText.TryPhrase(tail, "через", out _))
                    return (command, tail);
            }
        }
        return null;
    }

    private static FocusedWindow? CaptureFocusedWindow()
    {
        nint handle = GetForegroundWindow();
        if (handle == 0 || handle == GetShellWindow() || handle == GetDesktopWindow() ||
            GetWindowThreadProcessId(handle, out uint pid) == 0 || pid == (uint)Environment.ProcessId)
            return null;
        return new(handle, pid);
    }

    private async Task<string?> OperateOnFocusedWindowAsync(StepKind kind)
    {
        var context = focusedCommandWindow.Value;
        var target = context.IsRequest ? context.Target : CaptureFocusedWindow();
        if (target is null || !IsWindowVisible(target.Handle) ||
            GetWindowThreadProcessId(target.Handle, out uint owner) == 0 || owner != target.ProcessId)
            return "Активное окно недоступно.";

        if (kind == StepKind.MinimizeFocusedWindow)
            return ShowWindowAsync(target.Handle, 6) ? null : "Windows не позволила свернуть активное окно.";

        int result = WindowClose.Request(target.Handle, target.ProcessId);
        if (result == WindowClose.AccessDenied)
            result = await adminSession.SendAsync(target.Handle.ToInt64(), target.ProcessId);
        return result == 0 ? null : "Windows не позволила закрыть активное окно.";
    }

    private static string? MinimizeDesktopWindows()
    {
        object? shell = null;
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is not { } type ||
                (shell = Activator.CreateInstance(type)) is null)
                return "Оболочка Windows недоступна.";
            type.InvokeMember("MinimizeAll", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
            return null;
        }
        catch (Exception error) when (error is COMException or System.Reflection.TargetInvocationException or MissingMethodException)
        {
            return "Не удалось свернуть окна через оболочку Windows.";
        }
        finally
        {
            if (shell is not null && Marshal.IsComObject(shell))
                Marshal.ReleaseComObject(shell);
        }
    }

    private static bool TryReadShutdownDelay(string input, out TimeSpan delay)
    {
        if (CommandText.TryPhrase(input, "через", out string tail))
            input = tail;
        input = CommandText.PhraseKey(input) switch
        {
            "час" => "1 час",
            "минуту" => "1 минуту",
            "секунду" => "1 секунду",
            _ => input
        };
        return ReminderCommand.TryReadDuration(input, out delay, out string remainder) && remainder.Length == 0;
    }

    private string? ScheduleShutdown(string input)
    {
        bool immediate = CommandText.PhraseKey(input).Length == 0;
        TimeSpan delay = default;
        if (!immediate && !TryReadShutdownDelay(input, out delay))
            return "Укажи время выключения, например «через 30 минут».";

        if (PendingShutdown is { } previous)
            RemoveReminder(previous);
        if (immediate)
        {
            StartShutdownCountdown();
            return null;
        }
        if (ScheduleReminder(delay, "Выключить компьютер", ReminderAction.StartShutdownCountdown) is not { } reminder)
            return "Не удалось запланировать выключение.";
        reminder.Notice = notifications.ShowShutdown($"Выключение в {reminder.Due.ToLocalTime():dd.MM HH:mm:ss}.",
            () => RemoveReminder(reminder));
        return null;
    }

    private string CancelScheduledShutdown()
    {
        if (PendingShutdown is not { } reminder)
            return "Выключение не запланировано.";
        RemoveReminder(reminder);
        return "Выключение отменено.";
    }

    private static async Task<string?> ShutdownComputerAsync()
    {
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "/s", "/t", "0" }
            };
            using var process = Process.Start(start);
            if (process is null)
                return "Не удалось запустить выключение.";
            await process.WaitForExitAsync();
            return process.ExitCode == 0 ? null : $"Windows отклонила выключение (код {process.ExitCode}).";
        }
        catch (Win32Exception error)
        {
            return $"Не удалось выключить компьютер (код {error.NativeErrorCode}).";
        }
    }

    private sealed record VideoTarget(string Title, string Detail, Func<Task<bool>> Run);

    private static bool TryControlYouTube(FocusedWindow target, StepKind kind)
    {
        try
        {
            if (GetWindowThreadProcessId(target.Handle, out uint owner) == 0 || owner != target.ProcessId)
                return false;
            using var process = Process.GetProcessById((int)owner);
            if (!IsBrowserMediaSource(process.ProcessName) ||
                AutomationElement.FromHandle(target.Handle) is not { } root)
                return false;
            var buttons = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            var playerButtons = buttons.Cast<AutomationElement>().Where(button =>
                button.Current.IsEnabled && !button.Current.IsOffscreen &&
                button.Current.ClassName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("ytp-play-button")).Take(2).ToArray();
            if (playerButtons.Length != 1 || !playerButtons[0].TryGetCurrentPattern(InvokePattern.Pattern, out object pattern))
                return false;

            string label = CommandText.PhraseKey(playerButtons[0].Current.Name);
            if (CommandText.TryPhrase(label, "для активации кнопки", out string buttonLabel) ||
                CommandText.TryPhrase(label, "to activate the", out buttonLabel))
                label = buttonLabel;
            bool playing = label.StartsWith("пауза", StringComparison.Ordinal) || label.StartsWith("pause", StringComparison.Ordinal);
            bool paused = label.StartsWith("смотреть", StringComparison.Ordinal) ||
                label.StartsWith("воспроизвести", StringComparison.Ordinal) || label.StartsWith("play", StringComparison.Ordinal);
            if (kind == StepKind.PauseVideo && paused || kind == StepKind.ResumeVideo && playing)
                return true;
            if (kind != StepKind.ToggleVideo && !playing && !paused)
                return false;
            ((InvokePattern)pattern).Invoke();
            return true;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException or
                                      ElementNotAvailableException or ElementNotEnabledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<string?> ControlVideoAsync(StepKind kind)
    {
        try
        {
            var context = focusedCommandWindow.Value;
            if ((context.IsRequest ? context.Target : CaptureFocusedWindow()) is { } foreground &&
                await Task.Run(() => TryControlYouTube(foreground, kind)))
                return null;

            var targets = new List<VideoTarget>();
            if (ActiveBrowser?.CoreWebView2 is { } browser && await browser.ExecuteScriptAsync(
                    "Array.from(document.querySelectorAll('video')).some(v => v.currentSrc)") == "true")
            {
                targets.Add(new(browser.DocumentTitle, "Вкладка Ники", async () =>
                {
                    string action = kind switch
                    {
                        StepKind.PauseVideo => "video.pause()",
                        StepKind.ResumeVideo => "await video.play()",
                        _ => "if (video.paused) await video.play(); else video.pause()"
                    };
                    const string selectVideo = """
                        const video = Array.from(document.querySelectorAll('video'))
                          .filter(v => v.currentSrc)
                          .sort((a, b) => Number(a.paused) - Number(b.paused) ||
                            b.clientWidth * b.clientHeight - a.clientWidth * a.clientHeight)[0];
                        """;
                    // Await completion through DevTools so a rejected play request can be reported.
                    string result = await browser.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                        System.Text.Json.JsonSerializer.Serialize(new
                        {
                            expression = $"(async () => {{ {selectVideo} if (!video) return false; {action}; return true; }})()",
                            awaitPromise = true,
                            returnByValue = true
                        }));
                    using var response = System.Text.Json.JsonDocument.Parse(result);
                    return response.RootElement.GetProperty("result").TryGetProperty("value", out var value) &&
                        value.ValueKind == System.Text.Json.JsonValueKind.True;
                }));
            }

            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            foreach (var session in manager.GetSessions())
            {
                try
                {
                    string source = session.SourceAppUserModelId;
                    var playback = session.GetPlaybackInfo();
                    if (playback is null || playback.PlaybackStatus is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed
                        or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped ||
                        source.Contains("webview", StringComparison.OrdinalIgnoreCase) ||
                        source.Contains("NekoHelper", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var media = await session.TryGetMediaPropertiesAsync();
                    MediaPlaybackType? mediaType = media?.PlaybackType ?? playback.PlaybackType;
                    if (media is null || string.IsNullOrWhiteSpace(media.Title) || mediaType != MediaPlaybackType.Video &&
                        (mediaType is not null || !IsBrowserMediaSource(source)))
                        continue;
                    targets.Add(new(media.Title, source, async () => kind switch
                    {
                        StepKind.PauseVideo => await session.TryPauseAsync(),
                        StepKind.ResumeVideo => await session.TryPlayAsync(),
                        _ => await session.TryTogglePlayPauseAsync()
                    }));
                }
                catch (COMException)
                {
                    // The session may disappear when its tab closes.
                }
            }

            if (targets.Count == 0)
                return "Не нашла видео, которым можно управлять.";
            var chosen = targets.Count == 1 ? targets[0] :
                await ChooseAsync(targets, item => item.Title, item => item.Detail, "Выбрать видео");
            return chosen is null || await chosen.Run() ? null : "Плеер не принял команду.";
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return "Не удалось управлять воспроизведением видео.";
        }
    }

    private static bool IsBrowserMediaSource(string source) =>
        new[] { "chrome", "edge", "chromium", "firefox", "zen", "brave", "vivaldi", "opera", "yandex" }
            .Any(name => source.Contains(name, StringComparison.OrdinalIgnoreCase));

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    private static extern nint GetDesktopWindow();
}
