using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NekoHelper.App;

public partial class MainWindow
{
    private static readonly TimeSpan ReminderSnooze = TimeSpan.FromMinutes(5);
    private sealed class ScheduledReminder(DateTimeOffset due, string text) : INotifyPropertyChanged
    {
        public DateTimeOffset Due { get; } = due;
        public string Text { get; } = text;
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

    private void ScheduleReminder(TimeSpan delay, string text)
    {
        if (scenarioLifetime.IsCancellationRequested)
            return;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var reminder = new ScheduledReminder(now + delay, text);
        reminder.UpdateRemaining(now);
        int index = 0;
        while (index < reminders.Count && reminders[index].Due <= reminder.Due)
            index++;
        reminders.Insert(index, reminder);
        reminderTimer.Start();
    }

    private async Task DeliverDueRemindersAsync()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var due = reminders.TakeWhile(reminder => reminder.Due <= now).ToArray();
        if (due.Length == 0 || scenarioLifetime.IsCancellationRequested)
            return;
        foreach (var reminder in due)
            RemoveReminder(reminder);

        foreach (var reminder in due)
            notifications.ShowReminder(reminder.Text, () => ScheduleReminder(ReminderSnooze, reminder.Text));

        if (NikaVoiceEnabled.IsChecked == true && NikaVoiceVolume.Value > 0)
        {
            string spoken = string.Join(" ", due.Select(reminder => $"Напоминаю. {reminder.Text.TrimEnd('.', '!', '?')}."));
            await nikaVoice.SpeakAsync(spoken, NikaVoiceVolume.Value, duration => voice?.IgnorePlayback(duration));
        }
    }
}
