using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NekoHelper.App;

internal sealed record ApplicationEventRule(string ProcessName, bool OnStart, CommandStep[] Steps)
{
    public string Label => $"{ProcessName}.exe · {(OnStart ? "При запуске" : "При закрытии")}";
}

public partial class MainWindow
{
    private sealed record ApplicationEventOption(string Label, bool OnStart);

    private readonly DispatcherTimer applicationEventTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly Dictionary<string, bool> applicationStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<ApplicationEventRule> pendingApplicationEvents = new();
    private bool runningApplicationEvents;
    private bool checkingApplicationEvents;

    private void InitializeApplicationEvents()
    {
        ApplicationEventType.ItemsSource = new ApplicationEventOption[]
        {
            new("При запуске", true), new("При закрытии", false)
        };
        ApplicationEventType.SelectedIndex = 0;
        EventStepType.ItemsSource = StepOptions;
        EventStepType.SelectedIndex = 0;
        RefreshApplicationEventList();
        applicationEventTimer.Tick += async (_, _) => await CheckApplicationEventsAsync();
    }

    private void RefreshApplicationEventList(ApplicationEventRule? selected = null)
    {
        ApplicationEventsList.ItemsSource = settings.ApplicationEvents ?? [];
        ApplicationEventsList.SelectedItem = selected;
        if (selected is null)
            ClearApplicationEventEditor();
    }

    private void ClearApplicationEventEditor()
    {
        EventProcessName.Clear();
        ApplicationEventType.SelectedIndex = 0;
        EventSteps.Children.Clear();
        RemoveApplicationEventButton.IsEnabled = false;
    }

    private void SelectApplicationEvent(object sender, SelectionChangedEventArgs e)
    {
        if (ApplicationEventsList.SelectedItem is not ApplicationEventRule rule)
        {
            ClearApplicationEventEditor();
            return;
        }
        EventProcessName.Text = rule.ProcessName + ".exe";
        ApplicationEventType.SelectedValue = rule.OnStart;
        EventSteps.Children.Clear();
        foreach (CommandStep step in rule.Steps)
            AddCard(step, false, EventSteps);
        RemoveApplicationEventButton.IsEnabled = true;
        ApplicationEventStatus.Text = "";
    }

    private void NewApplicationEvent(object sender, RoutedEventArgs e)
    {
        ApplicationEventsList.SelectedIndex = -1;
        ClearApplicationEventEditor();
        ApplicationEventStatus.Text = "";
        EventProcessName.Focus();
    }

    private void AddApplicationEventStep(object sender, RoutedEventArgs e)
    {
        if (EventStepType.SelectedItem is StepOption option)
            AddCard(new(option.Kind, option.Kind == StepKind.Wait ? "1" : ""), true, EventSteps);
    }

    private static string ReadEventProcessName(string input)
    {
        string fileName = Path.GetFileName(input.Trim().Trim('"'));
        return fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
    }

    private void SaveApplicationEvent(object sender, RoutedEventArgs e)
    {
        string process = ReadEventProcessName(EventProcessName.Text);
        if (process.Length == 0 || process.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ApplicationEventStatus.Text = "Укажи имя процесса, например cs2.exe.";
            return;
        }
        if (ApplicationEventType.SelectedItem is not ApplicationEventOption option)
            return;

        CommandStep[] steps = ReadCommandSteps(EventSteps);
        if (steps.Length == 0 || steps.Any(step => !ValidStep(step)))
        {
            ApplicationEventStatus.Text = "Добавь хотя бы одно действие и проверь его параметры.";
            return;
        }

        var rules = (settings.ApplicationEvents ?? []).ToList();
        var selected = ApplicationEventsList.SelectedItem as ApplicationEventRule;
        if (rules.Any(rule => rule != selected && rule.OnStart == option.OnStart &&
            rule.ProcessName.Equals(process, StringComparison.OrdinalIgnoreCase)))
        {
            ApplicationEventStatus.Text = "Для этого процесса и события уже есть правило.";
            return;
        }

        var updated = new ApplicationEventRule(process, option.OnStart, steps);
        if (selected is null)
            rules.Add(updated);
        else
            rules[rules.IndexOf(selected)] = updated;
        settings = settings with { ApplicationEvents = rules.ToArray() };
        RefreshApplicationEventList(updated);
        RefreshApplicationEventMonitoring();
        ApplicationEventStatus.Text = SaveSettings() ? "Правило сохранено." : "Правило действует до закрытия. Настройки на диск не записаны.";
        _ = PrepareQwenAsync();
    }

    private void RemoveApplicationEvent(object sender, RoutedEventArgs e)
    {
        if (ApplicationEventsList.SelectedItem is not ApplicationEventRule rule)
            return;
        settings = settings with { ApplicationEvents = (settings.ApplicationEvents ?? []).Where(item => item != rule).ToArray() };
        RefreshApplicationEventList();
        RefreshApplicationEventMonitoring();
        ApplicationEventStatus.Text = SaveSettings() ? "Правило удалено." : "Правило удалено до закрытия. Настройки на диск не записаны.";
    }

    private void RefreshApplicationEventMonitoring()
    {
        var names = (settings.ApplicationEvents ?? []).Select(rule => rule.ProcessName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string oldName in applicationStates.Keys.Where(name => !names.Contains(name)).ToArray())
            applicationStates.Remove(oldName);

        names.ExceptWith(applicationStates.Keys);
        if (names.Count > 0)
        {
            var running = ReadRunningEventProcesses(names);
            if (running is not null)
                foreach (string name in names)
                    applicationStates[name] = running.Contains(name);
        }

        if (settings.ApplicationEvents is { Length: > 0 })
            applicationEventTimer.Start();
        else
            applicationEventTimer.Stop();
    }

    private static HashSet<string>? ReadRunningEventProcesses(HashSet<string> names)
    {
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Process[] processes;
        int session;
        try
        {
            using var current = Process.GetCurrentProcess();
            session = current.SessionId;
            processes = Process.GetProcesses();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            return null;
        }

        foreach (Process process in processes)
        {
            using (process)
            {
                try
                {
                    string name = process.ProcessName;
                    if (names.Contains(name) && process.SessionId == session)
                        running.Add(name);
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    // A process can exit during the scan.
                }
            }
        }
        return running;
    }

    private async Task CheckApplicationEventsAsync()
    {
        if (checkingApplicationEvents || settings.ApplicationEvents is not { Length: > 0 } rules)
            return;

        var names = rules.Select(rule => rule.ProcessName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? running;
        checkingApplicationEvents = true;
        try
        {
            running = await Task.Run(() => ReadRunningEventProcesses(names));
        }
        finally
        {
            checkingApplicationEvents = false;
        }

        if (running is null || scenarioLifetime.IsCancellationRequested ||
            !ReferenceEquals(settings.ApplicationEvents, rules))
            return;

        QueueApplicationEvents(names, running);
        if (!runningApplicationEvents && pendingApplicationEvents.Count > 0)
            _ = RunApplicationEventsAsync();
    }

    private void QueueApplicationEvents(HashSet<string> names, HashSet<string> running)
    {
        foreach (string name in names)
        {
            bool active = running.Contains(name);
            if (applicationStates.TryGetValue(name, out bool wasActive) && wasActive != active)
            {
                foreach (var rule in settings.ApplicationEvents ?? [])
                    if (rule.OnStart == active && rule.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase))
                        pendingApplicationEvents.Enqueue(rule);
            }
            applicationStates[name] = active;
        }
    }

    private async Task RunApplicationEventsAsync()
    {
        runningApplicationEvents = true;
        try
        {
            while (!scenarioLifetime.IsCancellationRequested && pendingApplicationEvents.TryDequeue(out var rule))
            {
                if (settings.ApplicationEvents?.Contains(rule) != true)
                    continue;
                string? error = await RunCommandStepsAsync(rule.Steps, rule.ProcessName);
                ApplicationEventStatus.Text = error is null ? $"Выполнено · {rule.Label}" : $"{rule.Label}\n{error}";
            }
        }
        finally
        {
            runningApplicationEvents = false;
        }
    }
}
