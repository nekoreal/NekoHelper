using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;

namespace NekoHelper.App;

internal sealed record VoiceCommandTiming(TimeSpan? Recognition, TimeSpan? Endpoint, TimeSpan? Whisper = null, string Engine = "Vosk");

public partial class MainWindow
{
    private sealed record HistoryEntry(string Text, string Summary, string Details);
    private readonly ObservableCollection<HistoryEntry> history = [];
    private readonly AsyncLocal<VoiceCommandTiming?> voiceHistoryTiming = new();
    private Window? historyWindow;
    private int historyGeneration;

    private void ChangeCommandHistory(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        settings = settings with { CommandHistoryEnabled = CommandHistoryEnabled.IsChecked == true };
        ApplyCommandHistorySetting();
        SaveSettings();
    }

    private void ApplyCommandHistorySetting()
    {
        bool enabled = settings.CommandHistoryEnabled;
        CommandHistoryButton.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (voice is not null)
            voice.CollectCommandTiming = enabled;
        if (!enabled)
        {
            historyGeneration++;
            historyWindow?.Close();
            history.Clear();
        }
    }

    private async Task SubmitWithTimingAsync(RequestWindow target, string text, VoiceCommandTiming? timing)
    {
        if (!settings.CommandHistoryEnabled)
        {
            await target.SubmitTranscriptAsync(text);
            return;
        }
        voiceHistoryTiming.Value = timing;
        try { await target.SubmitTranscriptAsync(text); }
        finally { voiceHistoryTiming.Value = null; }
    }

    private async Task<string?> RunCommandAsync(string command)
    {
        if (!settings.CommandHistoryEnabled)
            return await RunCommandCoreAsync(command, null);
        int generation = historyGeneration;
        long start = Stopwatch.GetTimestamp();
        var timing = voiceHistoryTiming.Value;
        var selected = new List<string>();
        string outcome = "Не удалось выполнить";
        try
        {
            string? result = await RunCommandCoreAsync(command, selected.Add);
            outcome = result ?? (selected.Count > 0 ? "Команда обработана" : "Нет подтверждённого действия");
            return result;
        }
        finally
        {
            if (generation == historyGeneration)
                RecordHistory(command, selected, outcome, timing, Stopwatch.GetElapsedTime(start));
        }
    }

    private void RecordHistory(string command, List<string> selected, string outcome, VoiceCommandTiming? timing, TimeSpan elapsed)
    {
        string action = selected.Count == 0 ? "Команда не определена" : string.Join(" → ", selected);
        string details = $"Выполнение · {Duration(elapsed)}";
        if (timing is not null)
            details += $"  |  Конец фразы (оценка) · {Duration(timing.Endpoint)}  |  {timing.Engine} · {Duration(timing.Recognition)}";
        if (timing?.Whisper is { } whisper)
            details += $"  |  Whisper · {Duration(whisper)}";
        if (history.Count >= 100)
            history.RemoveAt(history.Count - 1);
        history.Insert(0, new(command, $"{DateTime.Now:HH:mm:ss} · {command} → {action} → {outcome}", details));
    }

    private static string Duration(TimeSpan? duration) =>
        duration is { } time ? $"{time.TotalMilliseconds:F0} мс" : "—";

    private static string CommandHistoryLabel(CommandKind kind, string target) => kind switch
    {
        CommandKind.Open => $"Открыть {target}",
        CommandKind.CloseApp => $"Закрыть {target}",
        CommandKind.OpenBrowser => "Открыть в браузере Windows",
        CommandKind.SelectTab => $"Открыть вкладку {target}",
        CommandKind.StartGame => $"Запустить игру {target}",
        CommandKind.Search => $"Поиск Google · {target}",
        _ => "Ввод команды"
    };

    private static string MusicHistoryLabel(MusicAction action) => action switch
    {
        MusicAction.Track => "Включить песню",
        MusicAction.Category => "Включить категорию",
        MusicAction.Volume or MusicAction.Louder or MusicAction.Quieter => "Изменить громкость музыки",
        MusicAction.ToggleOrder => "Переключить порядок музыки",
        MusicAction.Play => "Включить музыку",
        MusicAction.Pause => "Пауза музыки",
        MusicAction.Stop => "Остановить музыку",
        MusicAction.Next => "Следующий трек",
        MusicAction.Previous => "Предыдущий трек",
        _ => "Открыть плеер"
    };

    private void OpenCommandHistory(object sender, RoutedEventArgs e)
    {
        if (historyWindow is not null)
        {
            historyWindow.Activate();
            return;
        }

        var panel = new DockPanel { Margin = new Thickness(16) };
        var editor = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(editor, Dock.Bottom);
        var repeat = new Button { Content = "Повторить", Padding = new Thickness(10, 4, 10, 4), IsEnabled = false };
        DockPanel.SetDock(repeat, Dock.Right);
        var input = new TextBox { Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetName(input, "Исправленная команда");
        editor.Children.Add(repeat);
        editor.Children.Add(input);
        panel.Children.Add(editor);

        var details = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(details, Dock.Bottom);
        panel.Children.Add(details);
        var list = new ListBox
        {
            ItemsSource = history, DisplayMemberPath = nameof(HistoryEntry.Summary),
            Background = new SolidColorBrush(Color.FromRgb(48, 49, 55)), Foreground = Brushes.WhiteSmoke
        };
        panel.Children.Add(list);
        var window = new Window
        {
            Title = "История команд Ники", Owner = this, ShowInTaskbar = false, Content = panel,
            Width = 780, Height = 410, MinWidth = 440, MinHeight = 250,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(40, 41, 45)), Foreground = Brushes.WhiteSmoke
        };

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not HistoryEntry entry)
                return;
            input.Text = entry.Text;
            details.Text = entry.Summary + Environment.NewLine + entry.Details;
        };
        input.TextChanged += (_, _) => repeat.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        repeat.Click += async (_, _) =>
        {
            string command = input.Text.Trim();
            if (command.Length == 0)
                return;
            repeat.IsEnabled = false;
            try
            {
                string? result = await RunCommandAsync(command);
                if (window.IsVisible)
                {
                    list.SelectedIndex = 0;
                    if (result is not null)
                        details.Text = result;
                }
            }
            finally { repeat.IsEnabled = !string.IsNullOrWhiteSpace(input.Text); }
        };
        if (history.Count > 0)
            list.SelectedIndex = 0;
        else
            details.Text = "История появится после выполнения первой команды.";
        historyWindow = window;
        window.Closed += (_, _) => historyWindow = null;
        window.Show();
    }
}

