using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace NekoHelper.App;

public partial class MainWindow
{
    private static readonly TimeSpan ReminderSnooze = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ShutdownGracePeriod = TimeSpan.FromSeconds(15);
    private enum ReminderAction { Notify, StartShutdownCountdown, Shutdown }

    private sealed class ScheduledReminder(DateTimeOffset due, string text, ReminderAction action) : INotifyPropertyChanged
    {
        public DateTimeOffset Due { get; } = due;
        public string Text { get; } = text;
        public ReminderAction Action { get; } = action;
        public OverlayNotifications.Notice? Notice { get; set; }
        public Window? CountdownWindow { get; set; }
        public string DueLabel => Due.ToLocalTime().ToString("dd.MM · HH:mm:ss");
        public string Remaining { get; private set; } = "";

        public event PropertyChangedEventHandler? PropertyChanged;

        public void UpdateRemaining(DateTimeOffset now)
        {
            var remaining = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((Due - now).TotalSeconds)));
            string label = remaining.TotalHours >= 1
                ? $"Осталось {(int)remaining.TotalHours}:{remaining.Minutes:00}:{remaining.Seconds:00}"
                : $"Осталось {remaining.Minutes}:{remaining.Seconds:00}";
            if (label == Remaining)
                return;
            Remaining = label;
            PropertyChanged?.Invoke(this, new(nameof(Remaining)));
        }
    }

    private readonly ObservableCollection<ScheduledReminder> reminders = [];
    private readonly DispatcherTimer reminderTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private ScheduledReminder? PendingShutdown => reminders.FirstOrDefault(item => item.Action != ReminderAction.Notify);

    private void InitializeReminders()
    {
        PendingReminders.ItemsSource = reminders;
        reminderTimer.Tick += async (_, _) =>
        {
            if (PendingReminders.IsVisible)
                UpdateReminderCountdowns();
            await DeliverDueRemindersAsync();
        };
    }

    private void ReminderListVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
            UpdateReminderCountdowns();
    }

    private void UpdateReminderCountdowns()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var reminder in reminders)
            reminder.UpdateRemaining(now);
    }

    private void DeleteReminder(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ScheduledReminder reminder })
            RemoveReminder(reminder);
    }

    private void RemoveReminder(ScheduledReminder reminder)
    {
        reminders.Remove(reminder);
        if (reminder.Notice is { } notice)
            notifications.Dismiss(notice);
        reminder.CountdownWindow?.Close();
        if (reminders.Count == 0)
            reminderTimer.Stop();
    }

    private string? ScheduleReminderCommand(string input)
    {
        if (!ReminderCommand.TryParse(input, out var reminder) || reminder is null)
            return ReminderCommand.Example;
        ScheduleReminder(reminder.Delay, reminder.Text);
        notifications.Show($"Напоминание поставлено на {DateTime.Now.Add(reminder.Delay):T}", new NoticeOptions(NoticeColor.Blue, 4));
        return null;
    }

    private ScheduledReminder? ScheduleReminder(TimeSpan delay, string text, ReminderAction action = ReminderAction.Notify)
    {
        if (scenarioLifetime.IsCancellationRequested)
            return null;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var reminder = new ScheduledReminder(now + delay, text, action);
        reminder.UpdateRemaining(now);
        int index = 0;
        while (index < reminders.Count && reminders[index].Due <= reminder.Due)
            index++;
        reminders.Insert(index, reminder);
        reminderTimer.Start();
        return reminder;
    }

    private void StartShutdownCountdown()
    {
        if (ScheduleReminder(ShutdownGracePeriod, "Выключить компьютер", ReminderAction.Shutdown) is not { } reminder)
            return;

        var label = new TextBlock { Foreground = Brushes.WhiteSmoke, FontSize = 14, Margin = new Thickness(0, 6, 0, 10) };
        label.SetBinding(TextBlock.TextProperty, new Binding(nameof(ScheduledReminder.Remaining)) { Source = reminder });
        var cancel = new Button { Content = "Отменить", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Left };
        cancel.Click += (_, _) => RemoveReminder(reminder);
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = "Выключение компьютера", Foreground = Brushes.WhiteSmoke, FontSize = 17 });
        content.Children.Add(label);
        content.Children.Add(cancel);
        var area = SystemParameters.WorkArea;
        var popup = new Window
        {
            Content = new Border
            {
                Child = content, CornerRadius = new CornerRadius(14), Padding = new Thickness(16),
                Background = new SolidColorBrush(Color.FromRgb(39, 41, 47)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(133, 111, 76)), BorderThickness = new Thickness(1)
            },
            Title = "Выключение компьютера", Width = 304, SizeToContent = SizeToContent.Height,
            Left = Math.Max(area.Left, area.Right - 320), Top = area.Top + 16,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
            Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false
        };
        reminder.CountdownWindow = popup;
        popup.Closed += (_, _) =>
        {
            reminder.CountdownWindow = null;
            if (reminders.Contains(reminder))
                RemoveReminder(reminder);
        };
        popup.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                RemoveReminder(reminder);
            }
        };
        popup.Show();
    }

    private bool IsShutdownCancellation(string input)
    {
        if (PendingShutdown is not { } shutdown)
            return false;
        string phrase = WithoutVoiceWake(input);
        return MatchDesktopCommand(phrase)?.Command.Kind == StepKind.CancelShutdown ||
            shutdown.Action == ReminderAction.Shutdown &&
            CommandText.PhraseKey(phrase) is "нет" or "отмена" or "отмени" or "стоп" or "не выключай" or "не выключай компьютер";
    }

    private async Task DeliverDueRemindersAsync()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var due = reminders.TakeWhile(reminder => reminder.Due <= now).ToArray();
        if (due.Length == 0 || scenarioLifetime.IsCancellationRequested)
            return;
        foreach (var reminder in due)
            RemoveReminder(reminder);

        if (due.Any(reminder => reminder.Action == ReminderAction.StartShutdownCountdown))
            StartShutdownCountdown();
        if (due.Any(reminder => reminder.Action == ReminderAction.Shutdown) && await ShutdownComputerAsync() is { } error)
            notifications.Show(error, new NoticeOptions(NoticeColor.Red, 8));

        var messages = due.Where(reminder => reminder.Action == ReminderAction.Notify).ToArray();
        foreach (var reminder in messages)
            notifications.ShowReminder(reminder.Text, () => ScheduleReminder(ReminderSnooze, reminder.Text));

        if (messages.Length > 0 && NikaVoiceEnabled.IsChecked == true && NikaVoiceVolume.Value > 0)
        {
            string spoken = string.Join(" ", messages.Select(reminder => $"Напоминаю. {reminder.Text.TrimEnd('.', '!', '?')}."));
            await nikaVoice.SpeakAsync(spoken, NikaVoiceVolume.Value, duration => voice?.IgnorePlayback(duration));
        }
    }
}
