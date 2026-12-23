using System.Windows;
using System.Windows.Controls;

namespace NekoHelper.App;

internal enum NikaMode { Normal, Game, Work, Rest }
internal enum ModeReplay { Original, On, Off }
internal sealed record ModePreset(bool ShowAvatar, int MusicPercent, ModeReplay Replay, CommandStep[]? EntrySteps = null);

public partial class MainWindow
{
    private sealed record ModeOption(NikaMode Mode, string Label, string Command, ModePreset Default);
    private sealed record ReplayOption(ModeReplay Mode, string Label);
    private sealed record ModeState(bool ShowAvatar, double MusicVolume, bool Replay);

    private static readonly ModeOption[] ModeOptions =
    [
        new(NikaMode.Game, "Игра", "игровой режим", new(false, 15, ModeReplay.On)),
        new(NikaMode.Work, "Работа", "рабочий режим", new(false, 20, ModeReplay.Original)),
        new(NikaMode.Rest, "Отдых", "режим отдыха", new(true, 45, ModeReplay.Original))
    ];
    private const string RestoreModeCommand = "верни обычный режим";
    private static IEnumerable<string> ModeCommands => ModeOptions.Select(option => option.Command).Append(RestoreModeCommand);

    private NikaMode activeMode;
    private ModeState? originalModeState;
    private bool switchingMode;
    private readonly AsyncLocal<HashSet<NikaMode>?> modeRoute = new();

    private void InitializeModes()
    {
        ModePicker.ItemsSource = ModeOptions;
        ModeReplayPicker.ItemsSource = new ReplayOption[]
        {
            new(ModeReplay.Original, "Как в обычном режиме"),
            new(ModeReplay.On, "Включить"),
            new(ModeReplay.Off, "Выключить")
        };
        ModeStepType.ItemsSource = StepOptions;
        ModeStepType.SelectedIndex = 0;
        ModePicker.SelectedIndex = 0;
        UpdateModeStatus();
    }

    private ModePreset PresetFor(ModeOption option) =>
        settings.ModePresets?.GetValueOrDefault(option.Mode) ?? option.Default;

    private void SelectModePreset(object sender, SelectionChangedEventArgs e)
    {
        if (ModePicker.SelectedItem is not ModeOption option)
            return;
        ModePreset preset = PresetFor(option);
        ModeAvatar.IsChecked = preset.ShowAvatar;
        ModeMusicVolume.Value = Math.Clamp(preset.MusicPercent, 0, 100);
        ModeReplayPicker.SelectedValue = preset.Replay;
        ModeSteps.Children.Clear();
        foreach (CommandStep step in preset.EntrySteps ?? [])
            AddCard(step, false, ModeSteps);
    }

    private void AddModeStep(object sender, RoutedEventArgs e)
    {
        if (ModeStepType.SelectedItem is StepOption option)
            AddCard(new(option.Kind, option.Kind == StepKind.Wait ? "1" : ""), true, ModeSteps);
    }

    private void SaveModePreset(object sender, RoutedEventArgs e)
    {
        if (ModePicker.SelectedItem is not ModeOption option || ModeReplayPicker.SelectedValue is not ModeReplay replayMode)
            return;
        CommandStep[] steps = ReadCommandSteps(ModeSteps);
        if (steps.Any(step => !ValidStep(step)))
        {
            ModeStatus.Text = "Проверь настройки действий режима.";
            return;
        }
        var presets = settings.ModePresets is { } existing
            ? new Dictionary<NikaMode, ModePreset>(existing) : new Dictionary<NikaMode, ModePreset>();
        presets[option.Mode] = new(ModeAvatar.IsChecked == true, (int)ModeMusicVolume.Value, replayMode, steps);
        settings = settings with { ModePresets = presets };
        ModeStatus.Text = SaveSettings() ? $"Настройки режима «{option.Label}» сохранены." :
            "Режим сохранён на время работы. Не удалось записать настройки на диск.";
        _ = PrepareQwenAsync();
    }

    private async void ApplySelectedMode(object sender, RoutedEventArgs e)
    {
        if (ModePicker.SelectedItem is ModeOption option)
            ModeStatus.Text = await SwitchModeAsync(option.Mode) ?? "";
    }

    private async void RestoreMode(object sender, RoutedEventArgs e) =>
        ModeStatus.Text = await SwitchModeAsync(NikaMode.Normal) ?? "";

    private async Task<string?> SwitchModeAsync(NikaMode mode, string query = "")
    {
        HashSet<NikaMode>? parentRoute = modeRoute.Value;
        if (parentRoute?.Contains(mode) == true)
            return "Действия режима образуют цикл переключений.";

        ModePreset? preset = mode == NikaMode.Normal ? null :
            PresetFor(ModeOptions.First(option => option.Mode == mode));
        string? error = await ApplyModeSettingsAsync(mode, preset);
        if (error is not null || preset?.EntrySteps is not { Length: > 0 } steps)
            return error;

        modeRoute.Value = parentRoute is null ? [mode] : [.. parentRoute, mode];
        try
        {
            return await RunCommandStepsAsync(steps, query);
        }
        finally
        {
            modeRoute.Value = parentRoute;
        }
    }

    private async Task<string?> ApplyModeSettingsAsync(NikaMode mode, ModePreset? preset)
    {
        if (switchingMode)
            return "Дождись завершения переключения режима.";
        if (mode == NikaMode.Normal && originalModeState is null)
        {
            ApplyAvatarOutline(null);
            return null;
        }

        switchingMode = true;
        try
        {
            var previous = originalModeState ?? new ModeState(AvatarVisibility.IsChecked == true, MusicPlayer.LibraryVolume.Value,
                replayCapture is not null && replayStop is null);
            ModeState target = previous;
            if (preset is not null)
            {
                bool repeat = preset.Replay switch
                {
                    ModeReplay.On => true,
                    ModeReplay.Off => false,
                    _ => previous.Replay
                };
                target = new(preset.ShowAvatar, Math.Clamp(preset.MusicPercent, 0, 100) / 100d, repeat);
            }

            if (replayStop is not null && replayObservation is { } stopping)
                await stopping;
            if (scenarioLifetime.IsCancellationRequested)
                return "Переключение режима отменено.";
            if (target.Replay != (replayCapture is not null))
            {
                if (SetReplay(target.Replay) is { } error)
                    return $"Не удалось переключить повтор. {error}";
                if (!target.Replay && replayObservation is { } stoppingReplay)
                    await stoppingReplay;
            }
            if (scenarioLifetime.IsCancellationRequested)
                return "Переключение режима отменено.";

            if (mode == NikaMode.Normal)
                ApplyAvatarOutline(null);
            AvatarVisibility.IsChecked = target.ShowAvatar;
            MusicPlayer.LibraryVolume.Value = target.MusicVolume;
            originalModeState = mode == NikaMode.Normal ? null : previous;
            activeMode = mode;
            UpdateModeStatus();
            return null;
        }
        finally
        {
            switchingMode = false;
        }
    }

    private void UpdateModeStatus()
    {
        string label = ModeOptions.FirstOrDefault(option => option.Mode == activeMode)?.Label ?? "Обычный";
        ActiveModeStatus.Text = $"Текущий режим · {label}";
        RestoreModeButton.IsEnabled = activeMode != NikaMode.Normal;
        ModeStatus.Text = "";
    }

    private static string CommandForMode(NikaMode mode) =>
        ModeOptions.FirstOrDefault(option => option.Mode == mode)?.Command ?? RestoreModeCommand;

    private static bool TryModeCommand(string input, out NikaMode mode)
    {
        if (CommandText.TryStripWake(input, out string spoken))
            input = spoken;
        mode = NormalizeAppName(input) switch
        {
            "игра" or "игровойрежим" or "режимигра" or "режимигры" or "включиигровойрежим" => NikaMode.Game,
            "работа" or "рабочийрежим" or "режимработа" or "режимработы" or "включирабочийрежим" => NikaMode.Work,
            "отдых" or "режимотдых" or "режимотдыха" or "включирежимотдыха" => NikaMode.Rest,
            "обычный" or "обычныйрежим" or "верниобычныйрежим" or "верниобычныенастройки" or "выключирежим" => NikaMode.Normal,
            _ => (NikaMode)(-1)
        };
        return Enum.IsDefined(mode);
    }
}
