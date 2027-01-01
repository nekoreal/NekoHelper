using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace NekoHelper.App;

public partial class MainWindow : Window
{
    private const int RequestHotkey = 1;
    private const int OverlayHotkey = 2;
    private const int AvatarHotkey = 3;
    private const int HotkeyMessage = 0x0312;
    private const int HitTestMessage = 0x0084;
    private OverlaySettings settings = OverlaySettings.Load();
    private readonly OverlayNotifications notifications;
    private bool musicVisible;
    private readonly DispatcherTimer settingsSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly SemaphoreSlim voiceRestartGate = new(1, 1);
    private int activeOperations;
    private readonly ActivationChime chime = new();
    private readonly NikaVoice nikaVoice = new();
    private int listeningPhraseUpdate;
    private readonly AdminSession adminSession = new();
    private bool avatarListening;
    private AvatarWindow? avatar;
    private System.Windows.Media.Color? avatarOutline;
    private bool avatarSuppressed;
    private TrayMenu? tray;
    private VoiceInput? voice;
    private WhisperCommandRecognizer? commandRecognizer;
    private CancellationTokenSource? commandRecognition;
    private string[] activeWakePhrases = [];
    private CancellationTokenSource? commandQueue;
    private int voiceGeneration;
    private bool updatingMicrophones;
    private bool wakeUtterance;
    private string? wakeGreeting;
    private long wakeGreetingUntil;
    private long voiceDeadline;
    private readonly DispatcherTimer listenTimeout = new() { Interval = TimeSpan.FromSeconds(8) };
    private HwndSource? source;
    private RequestWindow? request;
    private AnswerWindow? answerWindow;
    private Task<CoreWebView2Environment>? browserEnvironment;
    private readonly Dictionary<TabItem, TabTitle> tabTitles = new();
    private sealed class TabTitle(TextBlock label)
    {
        public TextBlock Label { get; } = label;
        public bool Renamed { get; set; }
    }
    private static readonly Uri Google = new("https://www.google.com/");

    public MainWindow()
    {
        InitializeComponent();
        InitializeShortcutCapture();
        notifications = new OverlayNotifications(OverlayOpacity);
        MusicPlayer.Notifications = notifications;
        MusicPlayer.DownloadLifetime = scenarioLifetime.Token;
        InitializeRecording();
        InitializeReplay();
        InitializeCommandSteps();
        InitializeModes();
        InitializeApplicationEvents();
        InitializeReminders();
        settings = settings with { AppCommands = settings.AppCommands?.Select(command =>
        {
            string? updated = command.BuiltInCommand switch
            {
                "включи трек" => "включи песню",
                "включи музыку из папки" => "включи категорию",
                _ => command.BuiltInCommand
            };
            return updated == command.BuiltInCommand ? command : command with
            {
                Name = command.Name == command.BuiltInCommand ? updated! : command.Name,
                BuiltInCommand = updated
            };
        }).Select(command => command is { BuiltInCommand: "включи категорию", Steps: { } steps }
            ? command with { Steps = steps.Select(step =>
                step.Kind == StepKind.Music && step.Argument.Contains("{запрос}", StringComparison.Ordinal)
                    ? step with { Kind = StepKind.PlayCategory } : step).ToArray() }
            : command).Select(command =>
            command.Responses is { Length: > 0 } ? command with {
                Steps = [.. GetEditableSteps(command), new CommandStep(StepKind.Speak,
                    string.Join(Environment.NewLine, command.Responses))], Responses = null
            } : command).ToArray() };
        RememberSize.IsChecked = settings.RememberSize;
        if (settings.RememberSize)
        {
            Width = Math.Max(MinWidth, Math.Min(settings.WindowWidth, SystemParameters.WorkArea.Width));
            Height = Math.Max(MinHeight, Math.Min(settings.WindowHeight, SystemParameters.WorkArea.Height));
        }
        SizeChanged += (_, _) =>
        {
            if (IsLoaded && WindowState == WindowState.Normal && RememberSize.IsChecked == true)
            {
                settings = settings with { WindowWidth = ActualWidth, WindowHeight = ActualHeight };
                ScheduleSettingsSave();
            }
        };
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.F11 && !EditingShortcut && Keyboard.FocusedElement is not TextBox { IsReadOnly: true })
            {
                ToggleFullScreen(this, args);
                args.Handled = true;
            }
        };
        MusicPlayer.OpenSearchSiteAsync = OpenMusicSearchSiteAsync;
        MusicPlayer.RestorePlaybackPreferences(settings.MusicPlayback);
        MusicPlayer.PlaybackPreferencesChanged += preferences =>
        {
            settings = settings with { MusicPlayback = preferences };
            ScheduleSettingsSave();
        };
        MusicPlayer.VolumeChanged += volume =>
        {
            if (originalModeState is not null || switchingMode)
                return;
            settings = settings with { MusicVolume = volume };
            ScheduleSettingsSave();
        };
        settingsSaveTimer.Tick += (_, _) => SaveSettings();
        OverlayOpacity.Value = settings.Opacity;
        AvatarOpacity.Value = settings.AvatarOpacity is >= 0.35 and <= 1 ? settings.AvatarOpacity : 1;
        AvatarSize.Value = settings.AvatarSize is >= 48 and <= 160 ? settings.AvatarSize : 84;
        AvatarVisibility.IsChecked = settings.ShowAvatar;
        CommandHistoryEnabled.IsChecked = settings.CommandHistoryEnabled;
        ApplyCommandHistorySetting();
        ChimeEnabled.IsChecked = settings.ChimeEnabled;
        ChimeVolume.Value = settings.ChimeVolume is >= 0 and <= 1 ? settings.ChimeVolume : 0.25;
        NikaVoiceEnabled.IsChecked = settings.NikaVoiceEnabled;
        SpeakOnVoiceWake.IsChecked = settings.VoiceWakeGreetingEnabled;
        NikaVoiceVolume.Value = settings.NikaVoiceVolume is >= 0 and <= 1 ? settings.NikaVoiceVolume : 0.35;
        NikaListeningPhrases.Text = string.Join(Environment.NewLine, CurrentListeningPhrases);
        ApplyWakePhrases();
        ConfigureSpeechPicker();
        InitializeVoiceLevel();
        InitializeVoiceChoice();
        Loaded += (_, _) =>
        {
            if (tray is null)
            {
                if (File.Exists(TelegramProfilePath) && File.Exists(TelegramSessionPath))
                    _ = EnsureTelegramConnectedAsync();
                RefreshApplicationEventMonitoring();
                tray = new TrayMenu(ShowOverlay, () => ShowRequest(), ToggleAvatar, Close);
                RefreshAppCommands();
                LoadMusicFolder(settings.MusicFolder, save: false);
                LoadMicrophones();
                VoiceEnabled.IsChecked = settings.VoiceEnabled;
                if (NikaVoiceEnabled.IsChecked == true)
                    _ = PrepareListeningPhrasesAsync();
                _ = adminSession.StartAsync();
            }
            RefreshAvatarVisibility();
        };
        listenTimeout.Tick += (_, _) => StopListening();
        SetBinding(OpacityProperty, new System.Windows.Data.Binding(nameof(OverlayOpacity.Value))
        {
            Source = OverlayOpacity
        });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (source is null)
        {
            ShortcutStatus.Text = "Глобальные сочетания недоступны.";
            return;
        }

        source.AddHook(HandleMessage);
        InitializeHotkeys();
    }

    private void ToggleSettings(object sender, RoutedEventArgs e)
    {
        bool open = SettingsPanel.Visibility != Visibility.Visible;
        SettingsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        UpdateContentVisibility();
    }

    private void HideOverlay(object sender, RoutedEventArgs e) => Hide();

    private void HideAllOverlayWindows()
    {
        clarificationWindow?.Close();
        avatarSuppressed = true;
        avatar?.Hide();
        request?.Close();
        answerWindow?.Close();
        replayPreview?.Close();
        MusicPlayer.HideSearch();
        Hide();
    }

    private void RememberSizeChanged(object sender, RoutedEventArgs e)
    {
        settings = settings with { RememberSize = RememberSize.IsChecked == true,
            WindowWidth = WindowState == WindowState.Normal ? ActualWidth : RestoreBounds.Width,
            WindowHeight = WindowState == WindowState.Normal ? ActualHeight : RestoreBounds.Height };
        SaveSettings();
    }

    private void ToggleFullScreen(object sender, RoutedEventArgs e)
    {
        bool expand = WindowState != WindowState.Maximized;
        WindowState = expand ? WindowState.Maximized : WindowState.Normal;
        FullScreenButton.Content = expand ? "❐" : "□";
        FullScreenButton.ToolTip = expand ? "Вернуть размер · F11" : "На весь экран · F11";
    }

    private void ShowOverlay()
    {
        avatarSuppressed = false;
        RefreshAvatarVisibility();
        Show();
        Activate();
    }

    private void ToggleAvatar()
    {
        if (avatarSuppressed && settings.ShowAvatar)
        {
            avatarSuppressed = false;
            RefreshAvatarVisibility();
            return;
        }
        avatarSuppressed = false;
        AvatarVisibility.IsChecked = AvatarVisibility.IsChecked != true;
    }

    private void SelectAppCommand(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != AppCommandsList)
            return;
        if (AppCommandsList.SelectedItem is AppCommand command)
        {
            AppCommandName.Text = command.Name;
            SetCommandShortcutDraft(command);
            AppCommandPhrases.Text = string.Join(Environment.NewLine, command.Phrases ?? []);
            LoadCommandSteps(GetEditableSteps(command));
            if (command.Responses is { Length: > 0 })
                AddCard(new(StepKind.Speak, string.Join(Environment.NewLine, command.Responses)), false);
            bool saved = (settings.AppCommands ?? []).Contains(command);
            bool canDelete = command.BuiltInCommand == TelegramCommand || (command.BuiltInCommand is null && saved);
            RemoveAppCommandButton.Visibility = canDelete ? Visibility.Visible : Visibility.Collapsed;
            RemoveAppCommandButton.IsEnabled = canDelete;
            ResetAppCommandButton.Visibility = command.BuiltInCommand is not null && saved
                ? Visibility.Visible : Visibility.Collapsed;
            AppCommandStatus.Text = command.BuiltInCommand is null
                ? "Действия выполняются сверху вниз."
                : "Встроенное действие можно заменить, переставить или дополнить.";
        }
        else
            ClearAppCommandEditor();
    }

    private void SaveAppCommand(object sender, RoutedEventArgs e)
    {
        string name = string.Join(' ', AppCommandName.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var previous = AppCommandsList.SelectedItem as AppCommand;
        var steps = ReadCommandSteps();
        if (steps.Any(step => !ValidStep(step)))
        {
            AppCommandStatus.Text = "Проверь параметры действий, время ожидания и пути к файлам.";
            return;
        }
        if (name.Length == 0 || steps.Length == 0)
        {
            AppCommandStatus.Text = "Укажи фразу и добавь хотя бы одно действие.";
            return;
        }
        var phrases = AppCommandPhrases.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (!CommandPhrases.IsValid(name) || name.Contains(CommandPhrases.Placeholder, StringComparison.Ordinal) ||
            phrases.Any(phrase => phrase.Length > 160 || !CommandPhrases.IsValid(phrase)))
        {
            AppCommandStatus.Text = "Название должно содержать слова. В каждой дополнительной фразе можно указать один {запрос}. До 160 символов на фразу.";
            return;
        }
        if (phrases.Any(phrase => phrase.Contains(CommandPhrases.Placeholder, StringComparison.Ordinal)) &&
            !steps.Any(step => step.Argument.Contains(CommandPhrases.Placeholder, StringComparison.Ordinal)))
        {
            AppCommandStatus.Text = "Чтобы передать услышанный текст, добавь {запрос} в параметры хотя бы одного действия.";
            return;
        }
        var phraseKeys = phrases.Prepend(name).Select(CommandPhrases.Key).ToHashSet(StringComparer.Ordinal);
        if (phraseKeys.Count != phrases.Length + 1)
        {
            AppCommandStatus.Text = "Убери повторяющиеся фразы и фразы, совпадающие с названием команды.";
            return;
        }
        var conflict = VisibleAppCommands().FirstOrDefault(item => item != previous &&
            ((item.Phrases ?? []).Append(item.Name).Append(item.BuiltInCommand ?? item.Name)
                .Any(phrase => phraseKeys.Contains(CommandPhrases.Key(phrase))) ||
             NormalizeAppName(item.Name) == NormalizeAppName(name)));
        if (conflict is not null)
        {
            AppCommandStatus.Text = $"Одна из фраз уже занята командой «{conflict.Name}».";
            return;
        }
        var commands = (settings.AppCommands ?? []).Where(item => item != previous).ToList();
        string executable = steps.FirstOrDefault(step => step.Kind == StepKind.OpenExe)?.Argument ?? "";
        var updated = new AppCommand(name, executable, previous?.BuiltInCommand, null, steps,
            phrases.Length == 0 ? null : phrases, draftCommandShortcut);
        if (!UpdateCommandHotkey(previous, updated))
            return;
        commands.Add(updated);
        settings = settings with { AppCommands = [.. commands.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)] };
        RefreshAppCommands(updated);
        AppCommandStatus.Text = SaveSettings() ? "Команда сохранена." : "Не удалось записать настройки на диск.";
        _ = PrepareQwenAsync();
    }

    private void RemoveAppCommand(object sender, RoutedEventArgs e)
    {
        if (AppCommandsList.SelectedItem is not AppCommand command || command.BuiltInCommand is not (null or TelegramCommand))
            return;
        RemoveCommandSettings(command, reset: false);
    }

    private void ResetAppCommand(object sender, RoutedEventArgs e)
    {
        if (AppCommandsList.SelectedItem is AppCommand { BuiltInCommand: not null } command)
            RemoveCommandSettings(command, reset: true);
    }

    private void RemoveCommandSettings(AppCommand command, bool reset)
    {
        var commands = settings.AppCommands ?? [];
        bool removeTelegram = !reset && command.BuiltInCommand == TelegramCommand;
        if (!removeTelegram && !commands.Contains(command))
            return;
        if (!SaveCommandList(settings with
            {
                AppCommands = [.. commands.Where(item => item != command)],
                TelegramCommandRemoved = settings.TelegramCommandRemoved || removeTelegram
            }))
            return;

        UpdateCommandHotkey(command, null);
        RefreshAppCommands(resetBuiltIn: reset ? command.BuiltInCommand : null);
        AppCommandStatus.Text = reset
            ? "Настройки сброшены. Восстановлены исходная фраза и действия."
            : $"Команда «{command.Name}» удалена.";
    }

    private bool SaveCommandList(OverlaySettings updated)
    {
        var previous = settings;
        settings = updated;
        if (SaveSettings())
            return true;
        settings = previous;
        AppCommandStatus.Text = "Не удалось сохранить изменения. Список команд остался прежним.";
        return false;
    }

    private void RestoreTelegramCommand(object sender, RoutedEventArgs e)
    {
        if (!settings.TelegramCommandRemoved)
            return;
        if (VisibleAppCommands().Any(item => (item.Phrases ?? []).Prepend(item.Name)
                .Any(phrase => NormalizeAppName(phrase.Replace(CommandPhrases.Placeholder, "")) == NormalizeAppName(TelegramCommand))))
        {
            AppCommandStatus.Text = "Фраза «Напиши в Telegram» уже занята. Сначала измени её в другой команде.";
            return;
        }
        if (!SaveCommandList(settings with { TelegramCommandRemoved = false }))
            return;
        RefreshAppCommands(resetBuiltIn: TelegramCommand);
        AppCommandStatus.Text = "Встроенная команда «Напиши в Telegram» восстановлена.";
    }

    private void NewAppCommand(object sender, RoutedEventArgs e)
    {
        AppCommandsList.SelectedItem = null;
        ClearAppCommandEditor();
        AppCommandName.Focus();
        AppCommandStatus.Text = "Укажи фразу и добавь действия по порядку.";
    }

    private void ClearAppCommandEditor()
    {
        RemoveAppCommandButton.Visibility = Visibility.Visible;
        RemoveAppCommandButton.IsEnabled = false;
        ResetAppCommandButton.Visibility = Visibility.Collapsed;
        SetCommandShortcutDraft(null);
        AppCommandName.Clear();
        AppCommandPhrases.Clear();
        LoadCommandSteps(null);
        AppCommandStatus.Text = "Выбери команду или создай новую.";
    }

    private IEnumerable<AppCommand> VisibleAppCommands()
    {
        var saved = settings.AppCommands ?? [];
        foreach (string command in CommandText.BuiltInExamples.Concat(MusicAndVideoCommands).Concat(ModeCommands)
                     .Concat(DesktopCommands.Select(item => item.Phrase)).Distinct())
        {
            if (settings.TelegramCommandRemoved && command == TelegramCommand)
                continue;
            yield return saved.FirstOrDefault(item => item.BuiltInCommand == command) ?? new(command, "", command);
        }
        foreach (var command in saved.Where(item => item.BuiltInCommand is null))
            yield return command;
    }

    private void RefreshAppCommands(AppCommand? selected = null, string? resetBuiltIn = null)
    {
        var visible = VisibleAppCommands().ToArray();
        RestoreTelegramCommandButton.Visibility = settings.TelegramCommandRemoved ? Visibility.Visible : Visibility.Collapsed;
        AppCommandsList.IsDropDownOpen = false;
        AppCommandsList.ItemsSource = visible;
        AppCommandsList.SelectedItem = selected ?? (resetBuiltIn is null ? null :
            visible.FirstOrDefault(command => command.BuiltInCommand == resetBuiltIn));
        if (AppCommandsList.SelectedItem is null)
            ClearAppCommandEditor();
    }

    private static string NormalizeAppName(string text) => AppCommandNames.Normalize(text);

    private IReadOnlyList<AppCommand> MatchAppCommands(string target, bool allowApproximate) =>
        AppCommandNames.Match((settings.AppCommands ?? []).Where(item => item.BuiltInCommand is null && item.ExePath.Length > 0), target, allowApproximate);

    private void ChangeAvatarAppearance(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded)
            avatar?.SetAppearance(AvatarOpacity.Value, AvatarSize.Value);
    }

    private void ChangeChimeEnabled(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
            SaveSettings();
    }

    private void ChangeNikaVoice(object sender, RoutedEventArgs e)
    {
        SaveNikaVoiceSettings();
        if (IsLoaded && NikaVoiceEnabled.IsChecked == true)
            _ = PrepareListeningPhrasesAsync();
    }

    private void ChangeNikaVoiceVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded)
            return;
        settings = settings with { NikaVoiceVolume = e.NewValue };
        ScheduleSettingsSave();
    }

    private void ChangeVoiceWakeGreeting(object sender, RoutedEventArgs e) => SaveNikaVoiceSettings();

    private void SaveNikaVoiceSettings()
    {
        if (!IsLoaded)
            return;
        settings = settings with
        {
            NikaVoiceEnabled = NikaVoiceEnabled.IsChecked == true,
            NikaVoiceVolume = NikaVoiceVolume.Value,
            VoiceWakeGreetingEnabled = SpeakOnVoiceWake.IsChecked == true,
        };
        SaveSettings();
    }

    private void ApplyWakePhrases()
    {
        IReadOnlyList<string> phrases = settings.WakePhrases is { Length: > 0 } custom
            ? custom : CommandText.DefaultWakePhrases;
        activeWakePhrases = phrases.OrderByDescending(phrase => phrase.Length).ToArray();
        WakePhrasesInput.Text = string.Join(Environment.NewLine, phrases);
    }

    private void SaveWakePhrases(object sender, RoutedEventArgs e)
    {
        var phrases = CommandText.ReadWakePhrases(WakePhrasesInput.Text);
        if (phrases.Length is 0 or > 16 || phrases.Any(phrase => phrase.Length > 60))
        {
            WakePhrasesStatus.Text = "Укажи от 1 до 16 обращений, до 60 символов каждое.";
            return;
        }
        UpdateWakePhrases(phrases);
    }

    private void ResetWakePhrases(object sender, RoutedEventArgs e) => UpdateWakePhrases(null);

    private void ConfigureSpeechPicker()
    {
        bool available = TinyAsr.FindModel() is not null;
        TinyMode.IsEnabled = TinyLowMode.IsEnabled = TinyOnlyMode.IsEnabled = TinyOnlyLowMode.IsEnabled = available;
        if (!available || !Enum.IsDefined(settings.SpeechEngine))
            settings = settings with { SpeechEngine = VoiceEngine.Vosk };
        WakeModePicker.SelectedIndex = settings.SpeechEngine switch
        {
            VoiceEngine.TinyAsr => 2,
            VoiceEngine.TinyAsrLowCpu => 3,
            VoiceEngine.TinyAsrOnly => 4,
            VoiceEngine.TinyAsrOnlyLowCpu => 5,
            _ => settings.UseDedicatedWake ? 0 : 1
        };
        UpdateSpeechHint();
    }

    private void UpdateSpeechHint()
    {
        WakeModeHint.Text = WakeModePicker.SelectedIndex switch
        {
            0 => "Отдельный словарь чаще слышит имя, но иногда срабатывает на постороннюю речь.",
            1 => "Vosk распознаёт всю фразу и точнее отличает обращение от похожих слов.",
            2 => "TinyASR обновляет текст по ходу речи. Если установлен Whisper, он уточняет сложные команды.",
            3 => "TinyASR реже обновляет текст, чтобы снизить нагрузку. Если установлен Whisper, он уточняет сложные команды.",
            4 => "TinyASR распознаёт обращение и все команды, включая длинные запросы. Whisper не запускается.",
            _ => "Только TinyASR, без Whisper. Текст обновляется реже, чтобы снизить нагрузку на процессор."
        };
        if (!TinyMode.IsEnabled)
            WakeModeHint.Text += " Для TinyASR нужна сборка с библиотекой и моделью.";
    }

    private async void ChangeWakeMode(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || WakeModePicker.SelectedIndex < 0)
            return;
        var engine = WakeModePicker.SelectedIndex switch
        {
            2 => VoiceEngine.TinyAsr,
            3 => VoiceEngine.TinyAsrLowCpu,
            4 => VoiceEngine.TinyAsrOnly,
            5 => VoiceEngine.TinyAsrOnlyLowCpu,
            _ => VoiceEngine.Vosk
        };
        settings = settings with
        {
            SpeechEngine = engine,
            UseDedicatedWake = engine == VoiceEngine.Vosk ? WakeModePicker.SelectedIndex == 0 : settings.UseDedicatedWake
        };
        UpdateSpeechHint();
        SaveSettings();
        if (VoiceEnabled.IsChecked == true)
            await RestartVoiceAsync();
    }

    private async void UpdateWakePhrases(string[]? phrases)
    {
        settings = settings with { WakePhrases = phrases };
        ApplyWakePhrases();
        WakePhrasesStatus.Text = SaveSettings() ? "Обращения сохранены." :
            "Обращения применены, но сохранить настройки не удалось.";
        if ((settings.SpeechEngine != VoiceEngine.Vosk || settings.UseDedicatedWake) && VoiceEnabled.IsChecked == true)
            await RestartVoiceAsync();
    }

    private bool TryStripVoiceWake(string text, out string rest) =>
        CommandText.TryStripConfiguredWake(text, activeWakePhrases, out rest);

    private string WithoutVoiceWake(string text) => TryStripVoiceWake(text, out string rest) ? rest : text;

    private string[] CurrentListeningPhrases => settings.ListeningPhrases is { Length: > 0 } phrases
        ? phrases : NikaVoice.DefaultListeningPhrases;

    private async void SaveListeningPhrases(object sender, RoutedEventArgs e)
    {
        var phrases = NikaListeningPhrases.Text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (phrases.Length > 8 || phrases.Any(phrase => phrase.Length > 100))
        {
            NikaListeningStatus.Text = "Можно сохранить до 8 фраз, по 100 символов каждая.";
            return;
        }
        settings = settings with { ListeningPhrases = phrases.Length == 0 ? null : phrases };
        NikaListeningPhrases.Text = string.Join(Environment.NewLine, CurrentListeningPhrases);
        SaveSettings();
        await PrepareListeningPhrasesAsync();
    }

    private async Task PrepareListeningPhrasesAsync()
    {
        int update = ++listeningPhraseUpdate;
        string[] phrases = CurrentListeningPhrases;
        NikaListeningStatus.Text = "Готовлю фразы…";
        if (qwenProfile is not null)
        {
            await PrepareQwenAsync();
            if (update == listeningPhraseUpdate)
                NikaListeningStatus.Text = "Состояние подготовки указано рядом с профилем Qwen.";
            return;
        }
        int ready = await nikaVoice.PrepareListeningAsync(phrases);
        if (update == listeningPhraseUpdate)
            NikaListeningStatus.Text = ready == phrases.Length ? "Фразы готовы." :
                ready == 0 ? "Фразы недоступны. Проверь файлы голоса Xenia." : $"Готово фраз: {ready} из {phrases.Length}.";
    }

    private void PreviewNikaVoice(object sender, RoutedEventArgs e) => PlayNikaListening();

    private bool PlayNikaListening() => PlayConfiguredListening((_, duration) => voice?.IgnorePlayback(duration));

    private bool PlayVoiceWakeGreeting() => PlayConfiguredListening((phrase, duration) =>
        {
            wakeGreeting = phrase;
            // The final transcript can arrive after the greeting audio has ended.
            wakeGreetingUntil = Environment.TickCount64 + (long)duration.TotalMilliseconds + 2000;
        });

    private void PreviewChime(object sender, RoutedEventArgs e)
    {
        chime.Play(ChimeVolume.Value);
        SaveSettings();
    }

    private void SetAvatarVisibility(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        if (originalModeState is null && !switchingMode)
        {
            settings = settings with { ShowAvatar = AvatarVisibility.IsChecked == true };
            SaveSettings();
        }
        RefreshAvatarVisibility();
    }

    private void RefreshAvatarVisibility()
    {
        if (AvatarVisibility.IsChecked == true && !avatarSuppressed)
        {
            if (avatar is null)
            {
                var window = new AvatarWindow(nikaVoice);
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(avatar, window))
                        avatar = null;
                };
                avatar = window;
                avatar.SetOutline(avatarOutline);
            }
            UpdateAvatarCaptureIndicators();
            avatar.SetAppearance(AvatarOpacity.Value, AvatarSize.Value);
            avatar.SetListening(avatarListening);
            avatar.SetBusy(activeOperations > 0);
            if (!avatar.IsVisible)
                avatar.Show();
        }
        else
            avatar?.Hide();
    }

    private async void PreviewAvatar(object sender, RoutedEventArgs e)
    {
        var button = (System.Windows.Controls.Button)sender;
        button.IsEnabled = false;
        var preview = new AvatarWindow(nikaVoice) { Owner = this };
        preview.SetAppearance(1, 150);
        preview.Left = Left + Math.Max(0, ActualWidth - preview.Width - 24);
        preview.Top = Top + 48;
        try
        {
            preview.Show();
            await Task.Delay(2000);
            if (!preview.IsVisible)
                return;
            preview.SetListening(true);
            PlayNikaListening();
            await Task.Delay(1800);
            if (!preview.IsVisible)
                return;
            preview.SetListening(false);
            preview.SetBusy(true);
            await Task.Delay(1800);
        }
        finally
        {
            if (preview.IsVisible)
                preview.Close();
            button.IsEnabled = true;
        }
    }

    private void UpdateAvatarCaptureIndicators() =>
        avatar?.SetCaptureIndicators(recording is not null && recordingStop is null,
            replayCapture is not null && replayStop is null);

    private string? SetAvatarOutline(string argument)
    {
        if (!TryReadAvatarColor(argument, out var color))
            return "Выбери цвет обводки или введи код #RRGGBB.";
        ApplyAvatarOutline(color);
        return null;
    }

    private void ApplyAvatarOutline(System.Windows.Media.Color? color)
    {
        avatarOutline = color;
        avatar?.SetOutline(color);
    }

    private void DragOverlay(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void ToggleMusic(object sender, RoutedEventArgs e)
    {
        musicVisible = !musicVisible || SettingsPanel.Visibility == Visibility.Visible;
        SettingsPanel.Visibility = Visibility.Collapsed;
        UpdateContentVisibility();
    }

    private void PickMusicFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Выбери папку с музыкой",
            InitialDirectory = settings.MusicFolder ?? MusicWidget.DefaultFolder
        };
        if (dialog.ShowDialog(this) == true)
            LoadMusicFolder(dialog.FolderName, save: true);
    }

    private void RefreshMusicFolder(object sender, RoutedEventArgs e) => LoadMusicFolder(settings.MusicFolder, save: false);

    private void ResetMusicFolder(object sender, RoutedEventArgs e) => LoadMusicFolder(null, save: true);

    private void LoadMusicFolder(string? folder, bool save)
    {
        string path = folder ?? MusicWidget.DefaultFolder;
        MusicFolderPath.Text = settings.MusicFolder ?? MusicWidget.DefaultFolder;
        double volume = originalModeState is null ? settings.MusicVolume : MusicPlayer.LibraryVolume.Value;
        if (MusicPlayer.LoadFolder(path, volume) is { } error)
        {
            MusicFolderStatus.Text = error;
            return;
        }

        MusicFolderPath.Text = path;
        MusicFolderStatus.Text = "Треки из этой папки появятся в категории «Общая». Каждая подпапка станет отдельной категорией.";
        if (save)
        {
            settings = settings with { MusicFolder = folder };
            if (!SaveSettings())
                MusicFolderStatus.Text = "Папка применена. Сохранить её в настройках не удалось.";
        }
    }

    private void UpdateContentVisibility()
    {
        bool settingsOpen = SettingsPanel.Visibility == Visibility.Visible;
        bool hasTabs = BrowserTabs.Items.Count > 1;
        BrowserPanel.Visibility = !settingsOpen && hasTabs ? Visibility.Visible : Visibility.Collapsed;
        WelcomePanel.Visibility = !settingsOpen && !hasTabs ? Visibility.Visible : Visibility.Collapsed;
        MusicPlayer.Visibility = !settingsOpen && musicVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScheduleSettingsSave()
    {
        settingsSaveTimer.Stop();
        settingsSaveTimer.Start();
    }

    private bool SaveSettings()
    {
        settingsSaveTimer.Stop();
        try
        {
            settings = settings with { Opacity = OverlayOpacity.Value, AvatarOpacity = AvatarOpacity.Value,
                AvatarSize = AvatarSize.Value, ChimeEnabled = ChimeEnabled.IsChecked == true, ChimeVolume = ChimeVolume.Value };
            settings.Save();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private IntPtr HandleMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == HitTestMessage && WindowState == WindowState.Normal && IsVisible && PresentationSource.FromVisual(this) is not null)
        {
            long coordinates = lParam.ToInt64();
            Point position = PointFromScreen(new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16))));
            int edge = ResizeHit(position);
            if (edge != 0)
            {
                handled = true;
                return new IntPtr(edge);
            }
        }
        if (message != HotkeyMessage)
            return IntPtr.Zero;
        if (EditingShortcut)
        {
            var status = CommandShortcutField.IsKeyboardFocused ? AppCommandStatus : SettingsStatus;
            status.Text = "Это сочетание уже назначено в Нике.";
            handled = true;
            return IntPtr.Zero;
        }
        handled = DispatchHotkey(wParam.ToInt32());
        return IntPtr.Zero;
    }

    private int ResizeHit(Point point)
    {
        const double edge = 8;
        const double corner = 18;
        bool left = point.X < edge, right = point.X >= ActualWidth - edge;
        bool top = point.Y < edge, bottom = point.Y >= ActualHeight - edge;
        if ((top && point.X < corner) || (left && point.Y < corner)) return 13; // HTTOPLEFT
        if ((top && point.X >= ActualWidth - corner) || (right && point.Y < corner)) return 14; // HTTOPRIGHT
        if ((bottom && point.X < corner) || (left && point.Y >= ActualHeight - corner)) return 16; // HTBOTTOMLEFT
        if ((bottom && point.X >= ActualWidth - corner) || (right && point.Y >= ActualHeight - corner)) return 17; // HTBOTTOMRIGHT
        if (left) return 10;
        if (right) return 11;
        if (top) return 12;
        return bottom ? 15 : 0;
    }

    private void OpenRequest(object sender, RoutedEventArgs e) => ShowRequest();

    private void ShowRequest(bool focus = true, bool playSignal = true)
    {
        var foreground = CaptureFocusedWindow();
        if (foreground is not null || request is null)
            requestWindowTarget = foreground;
        if (request is null)
        {
            request = new RequestWindow(RunCommandAsync, SuggestConfiguredCommands);
            request.ShowActivated = focus;
            request.Dismissed += CancelCommandQueue;
            request.Closed += (_, _) => { request = null; StopListening(); };
            bool greeted = focus && NikaVoiceEnabled.IsChecked == true && PlayNikaListening();
            if (greeted)
                wakeUtterance = false;
            request.Show();
            SetAvatarListening(true);
            if (playSignal && !greeted && ChimeEnabled.IsChecked == true)
                chime.Play(ChimeVolume.Value);
        }
        if (focus)
            request.FocusInput();
        if (voice is not null && (focus || voiceDeadline == 0))
            ArmListening();
    }

    private void ArmListening()
    {
        if (request is { AwaitingVolume: true })
            return;
        SetAvatarListening(true);
        voiceDeadline = Environment.TickCount64 + 8000;
        voice?.SetCommandListening(true);
        listenTimeout.Stop();
        listenTimeout.Start();
        request?.ShowListening(true);
    }

    private void StopListening()
    {
        commandRecognition?.Cancel();
        commandRecognition = null;
        SetAvatarListening(false);
        voiceDeadline = 0;
        voice?.EndCommandListening();
        wakeUtterance = false;
        listenTimeout.Stop();
        request?.ShowListening(false);
    }

    private void SetAvatarListening(bool listening)
    {
        avatarListening = listening;
        avatar?.SetListening(listening);
    }

    private async void ChangeVoiceEnabled(object sender, RoutedEventArgs e) => await RestartVoiceAsync();

    private void LoadMicrophones()
    {
        string id = settings.MicrophoneId ?? string.Empty;
        var devices = VoiceInput.ListMicrophones().ToList();
        var selected = devices.FirstOrDefault(device => device.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (selected is null)
        {
            string name = id.Split('|')[0];
            selected = new VoiceMicrophone(id, $"{name} (недоступен)", null);
            devices.Add(selected);
        }
        updatingMicrophones = true;
        try
        {
            VoiceMicrophonePicker.ItemsSource = devices;
            VoiceMicrophonePicker.SelectedItem = selected;
        }
        finally { updatingMicrophones = false; }
    }

    private async void RefreshMicrophoneList(object sender, RoutedEventArgs e)
    {
        LoadMicrophones();
        if (VoiceEnabled.IsChecked == true)
            await RestartVoiceAsync();
    }

    private async void ChangeMicrophone(object sender, SelectionChangedEventArgs e)
    {
        if (updatingMicrophones || VoiceMicrophonePicker.SelectedItem is not VoiceMicrophone selected)
            return;
        settings = settings with { MicrophoneId = selected.Id };
        SaveSettings();
        if (VoiceEnabled.IsChecked == true)
            await RestartVoiceAsync();
    }

    private async Task RestartVoiceAsync()
    {
        int generation = ++voiceGeneration;
        voiceLevelTimer.Stop();
        StopListening();
        commandRecognizer = null;
        if (VoiceEnabled.IsChecked != true)
        {
            VoiceStatus.Text = "Микрофон выключен.";
            if (settings.VoiceEnabled)
            {
                settings = settings with { VoiceEnabled = false };
                SaveSettings();
            }
        }
        await voiceRestartGate.WaitAsync();
        try
        {
            if (generation != voiceGeneration)
                return;
            if (voice is { } previous)
            {
                voice = null;
                await Task.Run(previous.Dispose);
                if (generation != voiceGeneration)
                    return;
            }
            if (VoiceEnabled.IsChecked == true)
                await StartVoiceAsync(generation);
        }
        catch (Exception error)
        {
            ReportVoiceError(generation, error);
        }
        finally
        {
            voiceRestartGate.Release();
        }
    }

    private async Task StartVoiceAsync(int generation)
    {
        if (VoiceMicrophonePicker.SelectedItem is not VoiceMicrophone { DeviceNumber: int deviceNumber })
        {
            VoiceStatus.Text = "Выбранный микрофон недоступен. Подключи его, нажми «Обновить» или выбери другой.";
            return;
        }
        bool useVosk = settings.SpeechEngine == VoiceEngine.Vosk;
        if ((useVosk ? VoiceInput.FindModel() : TinyAsr.FindModel()) is not { } model)
        {
            VoiceEnabled.IsChecked = false;
            VoiceStatus.Text = useVosk
                ? "Русская модель Vosk не найдена. Помести vosk-model-small-ru-0.22 в папку models."
                : "Файлы TinyASR недоступны. Выбери Vosk или восстанови комплект TinyASR.";
            return;
        }

        VoiceStatus.Text = "Загружаю модель…";
        VoiceInput? input = null;
        try
        {
            string[]? wakePhrases = !useVosk || settings.UseDedicatedWake ? activeWakePhrases : null;
            var whisper = WhisperCommandRecognizer.Find(settings.SpeechEngine);
            input = await VoiceInput.CreateAsync(model, deviceNumber, wakePhrases, whisper is not null, settings.SpeechEngine);
            if (generation != voiceGeneration)
            {
                await Task.Run(input.Dispose);
                return;
            }
            commandRecognizer = whisper;
            input.Transcript += (text, final, alternatives, audio, timing) => Dispatcher.InvokeAsync(() =>
            {
                if (generation == voiceGeneration)
                    HandleTranscript(final && clarificationWindow is null ? PreferKnownCommand(text, alternatives) : text, final, audio, alternatives, timing);
            });
            input.Failed += error => Dispatcher.InvokeAsync(() => ReportVoiceError(generation, error));
            input.CollectCommandTiming = settings.CommandHistoryEnabled;
            input.Signal.BoostDb = settings.VoiceBoostDb;
            input.Start();
            voice = input;
            UpdateVoiceLevelTimer();
            settings = settings with { VoiceEnabled = true };
            SaveSettings();
            string wakeMode = input.DedicatedWakeActive ? "Жду голосового обращения." : "Распознаю всю речь.";
            if (useVosk && wakePhrases is not null && !input.DedicatedWakeActive)
                wakeMode = "Обращения недоступны для отдельного распознавания. Распознаю всю речь.";
            else if (input.UnsupportedWakePhrases.Length > 0)
                wakeMode += $" В словаре Vosk нет: {string.Join(", ", input.UnsupportedWakePhrases)}.";
            VoiceStatus.Text = $"{input.EngineName} · {wakeMode}" +
                (commandRecognizer is null ? "" : " Сложные команды уточняет Whisper.");
        }
        catch (Exception error)
        {
            input?.Dispose();
            ReportVoiceError(generation, error);
        }
    }

    private string PreferKnownCommand(string first, IReadOnlyList<string> alternatives)
    {
        if (alternatives.Count == 0 || (alternatives.Count == 1 && alternatives[0] == first))
            return first;
        if (request is null)
            first = CommandText.PreferWakeTranscript(first, alternatives, activeWakePhrases);
        bool firstHasWake = TryStripVoiceWake(first, out string remainder);
        string primaryText = firstHasWake ? remainder : first;
        var primary = CommandText.Parse(primaryText);
        if (primary.Kind is not (CommandKind.Open or CommandKind.StartGame) ||
            IsKnownLaunch(primary) || IsRecognizedMediaOrSequence(primaryText))
            return first;
        foreach (string alternative in alternatives)
        {
            if (alternative == first || TryStripVoiceWake(alternative, out string rest) != firstHasWake)
                continue;
            if (IsKnownLaunch(CommandText.Parse(firstHasWake ? rest : alternative)))
                return alternative;
        }
        return first;
    }

    private bool IsKnownLaunch(CommandText command) => IsBuiltInLaunch(command) ||
        (command.Kind == CommandKind.Open && MatchAppCommands(command.Argument, allowApproximate: true).Count > 0);

    private static bool IsBuiltInLaunch(CommandText command) => command switch
    {
        { Kind: CommandKind.StartGame, Argument: "Deadlock" or "Counter-Strike 2" } => true,
        { Kind: CommandKind.Open, Argument: "Steam" or "YouTube" or "GitHub" or "Discord" or "v2RayTun" or "Radmin VPN" } => true,
        _ => false
    };

    private void ReportVoiceError(int generation, Exception error)
    {
        if (generation != voiceGeneration)
            return;
        VoiceEnabled.IsChecked = false;
        VoiceStatus.Text = $"Не удалось включить распознавание: {error.Message}";
    }

    private async void HandleTranscript(string text, bool final, byte[]? audio, IReadOnlyList<string> alternatives, VoiceCommandTiming? timing)
    {
        text = CommandText.CleanTranscript(text);
        bool wake = TryStripVoiceWake(text, out string addressedText);
        if (final && IsShutdownCancellation(text))
        {
            notifications.Show(CancelScheduledShutdown(), new NoticeOptions());
            return;
        }
        if (final && commandQueue is not null && SpokenCommandQueue.IsCancellation(addressedText))
        {
            CancelCommandQueue();
            return;
        }
        if (request is { AwaitingVolume: true } volumeRequest)
        {
            if (final)
            {
                if (NormalizeAppName(addressedText) is "отмена" or "отмени" or "стоп" or "стой")
                    volumeRequest.CancelVolumeReply();
                else
                    volumeRequest.SubmitVolumeReply(addressedText, alternatives.Select(CommandText.CleanTranscript).Select(WithoutVoiceWake));
            }
            return;
        }
        if (clarificationWindow is { } choice)
        {
            if (final)
                choice.AcceptVoice(addressedText);
            return;
        }
        if (answerWindow is { } answer &&
            NormalizeAppName(addressedText)
                is "стоп" or "стой" or "никастоп" or "никастой")
        {
            answer.Close();
            return;
        }
        if (commandRecognition is not null || commandQueue is not null)
            return;
        bool spokenWake = settings.VoiceWakeGreetingEnabled && NikaVoiceEnabled.IsChecked == true;
        if (wake)
        {
            if (!wakeUtterance)
            {
                bool greeted = spokenWake && PlayVoiceWakeGreeting();
                ShowRequest(focus: false, playSignal: addressedText.Length == 0 && !greeted);
            }
            wakeUtterance = true;
            text = addressedText;
        }
        if (voiceDeadline <= Environment.TickCount64 || request is null)
            return;
        string? greeting = Environment.TickCount64 < wakeGreetingUntil ? wakeGreeting : null;
        text = CommandText.WithoutWakeGreeting(text, greeting);
        if (!final)
        {
            request.ShowTranscript(text);
            return;
        }
        if (text.Length == 0 && (wake || greeting is not null || audio is null || commandRecognizer is null))
        {
            if (wake || wakeUtterance)
            {
                wakeUtterance = false;
                ArmListening();
            }
            return;
        }
        RequestWindow target = request;
        string initialText = text;
        bool verifyWake = voice?.DedicatedWakeActive != true && wakeUtterance && !wake;
        StopListening();
        // A single final transcript without a second decoder has nothing to rank.
        // Leave application, game and library lookups to the command dispatcher.
        if (!verifyWake && ((audio is null && alternatives.Count == 0) || CanUseTranscriptImmediately(text, alternatives, greeting)))
        {
            await SubmitWithTimingAsync(target, text, timing);
            return;
        }

        if (audio is not null && commandRecognizer is { } whisper)
        {
            using var recognition = new CancellationTokenSource();
            commandRecognition = recognition;
            long whisperStarted = settings.CommandHistoryEnabled ? Stopwatch.GetTimestamp() : 0;
            BeginActivity();
            target.ShowVoiceStatus("Распознаю команду…");
            try
            {
                string refined = await Task.Run(() => whisper.RecognizeAsync(audio, recognition.Token));
                refined = CommandText.CleanTranscript(refined);
                bool confirmedWake = TryStripVoiceWake(refined, out string command);
                if (confirmedWake)
                    refined = command;
                refined = CommandText.WithoutWakeGreeting(refined, greeting);
                if (string.IsNullOrWhiteSpace(refined) || (verifyWake && !confirmedWake))
                {
                    if (!recognition.IsCancellationRequested)
                    {
                        target.ShowTranscript(string.Empty);
                        ArmListening();
                    }
                    return;
                }
                if (IsRecognizedMediaOrSequence(text) && !IsRecognizedMediaOrSequence(refined) &&
                    CommandText.Parse(refined).Kind == CommandKind.Question)
                    refined = text;
                if (!IsRecognizedMediaOrSequence(refined) && CommandText.GetExplicitOpenTarget(text) is not null &&
                    CommandText.Parse(refined).Kind is CommandKind.Question or CommandKind.Search)
                {
                    if (!recognition.IsCancellationRequested)
                    {
                        target.ShowTranscript(text);
                        ArmListening();
                        target.ShowVoiceStatus("Не расслышала, что открыть. Повтори название вместе с «открой».");
                    }
                    return;
                }
                if (CommandText.Parse(text).Kind == CommandKind.CloseApp &&
                    CommandText.Parse(refined).Kind != CommandKind.CloseApp)
                {
                    if (!recognition.IsCancellationRequested)
                    {
                        target.ShowTranscript(text);
                        ArmListening();
                        target.ShowVoiceStatus("Уточни команду. Например, «Закрой Steam».");
                    }
                    return;
                }
                text = refined;
            }
            catch (Exception) when (!recognition.IsCancellationRequested)
            {
                if (verifyWake || string.IsNullOrWhiteSpace(text))
                {
                    ArmListening();
                    return;
                }
                VoiceStatus.Text = "Whisper не обработал команду. Использую первую расшифровку.";
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (whisperStarted != 0 && settings.CommandHistoryEnabled)
                    timing = (timing ?? new(null, null)) with { Whisper = Stopwatch.GetElapsedTime(whisperStarted) };
                if (commandRecognition == recognition)
                    commandRecognition = null;
                EndActivity();
            }
            if (recognition.IsCancellationRequested || request != target)
                return;
        }
        else if (verifyWake)
        {
            ArmListening();
            return;
        }
        if (SpokenCommandQueue.Split(text).Length == 1 &&
            CommandText.Parse(text) is { Kind: CommandKind.StartGame, Argument.Length: > 0 })
        {
            try
            {
                var installed = await Task.Run(SteamGames.ListInstalled);
                var originalSequence = FindCommandSequence(text)?.Command;
                var candidates = alternatives.Prepend(initialText).Select(CommandText.CleanTranscript).Select(WithoutVoiceWake)
                    .Where(candidate => FindCommandSequence(candidate)?.Command == originalSequence);
                text = SteamGames.PreferInstalledTranscript(installed, text, candidates, settings.SteamGameAliases);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Debug.WriteLine(error.Message);
            }
        }
        else if (SpokenCommandQueue.Split(text).Length == 1)
        {
            var candidates = alternatives.Prepend(initialText).Select(CommandText.CleanTranscript).Select(WithoutVoiceWake).ToArray();
            text = PreferMusicTrackTranscript(PreferMusicCategoryTranscript(text, candidates), candidates);
        }
        if (request == target)
            await SubmitWithTimingAsync(target, text, timing);
    }

    private void ShowMusicPlayer()
    {
        musicVisible = true;
        SettingsPanel.Visibility = Visibility.Collapsed;
        UpdateContentVisibility();
        Show();
    }

    private async Task<string?> RunCommandCoreAsync(string command, Action<string>? selected)
    {
        if (IsShutdownCancellation(command))
        {
            selected?.Invoke("Отменить выключение компьютера");
            return CancelScheduledShutdown();
        }
        if (commandQueue is not null)
        {
            if (!SpokenCommandQueue.IsCancellation(command))
                return "Очередь уже выполняется.";
            selected?.Invoke("Отменить очередь команд");
            CancelCommandQueue();
            return null;
        }

        var previousWindowTarget = focusedCommandWindow.Value;
        focusedCommandWindow.Value = (true, request is null ? CaptureFocusedWindow() : requestWindowTarget);
        BeginActivity();
        try
        {
            var commands = SpokenCommandQueue.Split(command);
            if (commands.Length == 1)
                return await ExecuteCommandAsync(command, match => { if (match is not null) selected?.Invoke(match.Name); }, route: selected);

            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(scenarioLifetime.Token);
            var source = request;
            commandQueue = cancellation;
            try
            {
                return await SpokenCommandQueue.RunAsync(commands,
                    item => ExecuteCommandAsync(item, match => { if (match is not null) selected?.Invoke(match.Name); }, waitForAnswer: true, route: selected),
                    index => source?.ShowVoiceStatus($"Выполняю команду {index} из {commands.Length}…"),
                    cancellation.Token);
            }
            finally
            {
                commandQueue = null;
            }
        }
        finally
        {
            focusedCommandWindow.Value = previousWindowTarget;
            EndActivity();
        }
    }

    private void CancelCommandQueue()
    {
        if (commandQueue is not { IsCancellationRequested: false } queue)
            return;
        queue.Cancel();
        request?.CancelVolumeReply();
        clarificationWindow?.Close();
        steamGamePicker?.Close();
        answerWindow?.Close();
    }

    private void BeginActivity()
    {
        activeOperations++;
        avatar?.SetBusy(true);
    }

    private void EndActivity()
    {
        if (--activeOperations == 0)
            avatar?.SetBusy(false);
    }

    private async Task<string?> ExecuteCommandAsync(string command, Action<AppCommand?> onMatched, bool allowSequences = true,
        bool waitForAnswer = false, Action<string>? route = null)
    {
        if (CommandText.TryStripWake(command, out string spoken))
            command = spoken;
        if (allowSequences)
        {
            var commands = (settings.AppCommands ?? []).Where(item => item.Steps is { Length: > 0 }).ToArray();
            string? open = CommandText.GetExplicitOpenTarget(command);
            var exact = MatchSequenceNames(commands, command, null, approximate: false);
            if (exact.Count > 1)
                return await RunChosenSequenceAsync(exact, onMatched);
            if (exact.Count == 0)
            {
                var phraseMatches = MatchCommandPhrases(commands, command);
                if (phraseMatches.FirstOrDefault() is { } best)
                {
                    var tied = phraseMatches.TakeWhile(match => match.Specificity == best.Specificity).ToArray();
                    var matched = tied.Length == 1 ? best :
                        await ChooseAsync(tied, match => match.Command.Name, match => match.Query);
                    if (matched is null)
                        return null;
                    onMatched(matched.Command);
                    return await RunCommandStepsAsync(matched.Command.Steps!, matched.Query);
                }
            }
            if (exact.Count == 0 && open is not null)
            {
                var openMatches = MatchSequenceNames(commands, command, open, approximate: false);
                if (openMatches.Count > 1)
                    return await RunChosenSequenceAsync(openMatches, onMatched);
            }
            if (FindCommandSequence(command) is { } sequence)
            {
                onMatched(sequence.Command);
                return await RunCommandStepsAsync(sequence.Command.Steps!, sequence.Argument);
            }
            if (open is not null)
            {
                var similar = MatchSequenceNames(commands.Where(item => item.BuiltInCommand is null), command, open, approximate: true);
                if (similar.Count > 1)
                    return await RunChosenSequenceAsync(similar, onMatched);
            }
        }
        if (MatchDesktopCommand(command) is { } desktop)
        {
            onMatched(null);
            route?.Invoke(desktop.Command.Phrase);
            return await RunCommandStepAsync(new(desktop.Command.Kind, desktop.Argument), desktop.Argument);
        }
        if (TryTelegramCommand(command, out string telegramMessage))
        {
            // A disabled message command must not fall through to a web search with the message text.
            if (settings.TelegramCommandRemoved)
                return "Команда «Напиши в Telegram» удалена. Вернуть её можно в разделе «Мои команды».";
            onMatched(null);
            route?.Invoke("Отправить в Telegram");
            return await SendTelegramAsync(telegramMessage);
        }
        if (ReminderCommand.TryParse(command, out _))
        {
            onMatched(null);
            route?.Invoke("Установить напоминание");
            return ScheduleReminderCommand(command);
        }
        if (TryModeCommand(command, out var mode))
        {
            onMatched(null);
            route?.Invoke(CommandForMode(mode));
            return await SwitchModeAsync(mode);
        }
        if (MusicRecognition.TryCommand(command, out string musicSource))
        {
            onMatched(null);
            route?.Invoke("Распознать музыку");
            return StartMusicRecognition(musicSource);
        }
        command = ResolveMediaAlias(command, out AppCommand? mediaCommand);
        if (TryRecordingCommand(command, out var recordingAction, out string recordingArgument))
        {
            onMatched(mediaCommand);
            if (mediaCommand is null)
                route?.Invoke("Управление записью или повтором");
            return await RunCommandStepAsync(new(recordingAction, recordingArgument), recordingArgument);
        }
        if (TryVideoQuery(command, out string videoQuery))
        {
            onMatched(mediaCommand);
            if (mediaCommand is null)
                route?.Invoke("Поиск видео");
            return await OpenVideoSearchAsync(videoQuery);
        }
        if (TryMusicSearchQuery(command, out string musicSearch))
        {
            onMatched(mediaCommand);
            if (mediaCommand is null)
                route?.Invoke("Поиск музыки");
            MusicPlayer.ShowMusicSearch(musicSearch);
            return null;
        }
        if (IsHideOverlayCommand(command))
        {
            onMatched(null);
            route?.Invoke("Скрыть оверлей");
            HideAllOverlayWindows();
            return null;
        }
        if (MusicCommand.Parse(command) is { } music)
        {
            onMatched(mediaCommand);
            if (mediaCommand is null)
                route?.Invoke(MusicHistoryLabel(music.Action));
            if (music.Action == MusicAction.Show)
                ShowMusicPlayer();
            return music.Action switch
            {
                MusicAction.Track => await PlayRequestedTrackAsync(music.Argument, showPlayer: false),
                MusicAction.Category => await PlayRequestedCategoryAsync(music.Argument, showPlayer: false),
                MusicAction.Volume => await SetRequestedMusicVolumeAsync(music.Argument),
                _ => MusicPlayer.Run(music.Action, music.Argument)
            };
        }
        var overrides = (settings.AppCommands ?? []).Where(item => item.BuiltInCommand is not null).ToArray();
        string? openTarget = CommandText.GetExplicitOpenTarget(command);
        var renamed = AppCommandNames.Match(overrides, command, allowApproximate: false);
        if (renamed.Count == 0 && openTarget is not null)
            renamed = AppCommandNames.Match(overrides, openTarget, allowApproximate: true);
        if (renamed.Count > 0)
        {
            var chosen = await ChooseCommandAsync(renamed);
            if (chosen is null)
                return null;
            if (chosen.ExePath.Length > 0)
            {
                onMatched(chosen);
                return await LaunchCustomAppAsync(chosen);
            }
            command = chosen.BuiltInCommand!;
        }
        var parsed = CommandText.Parse(command);
        string target = parsed.Argument;
        if (parsed.Kind is CommandKind.Open or CommandKind.StartGame &&
            CommandText.GetExplicitOpenTarget(command) is { Length: > 0 } spokenName)
        {
            var custom = MatchAppCommands(spokenName, allowApproximate: !IsBuiltInLaunch(parsed));
            if (custom.Count == 0 && parsed.Kind == CommandKind.Open && spokenName != target)
                custom = MatchAppCommands(target, allowApproximate: false);
            if (custom.Count > 0)
            {
                var chosen = await ChooseCommandAsync(custom);
                if (chosen is null)
                    return null;
                onMatched(chosen);
                return await LaunchCustomAppAsync(chosen);
            }
        }
        var configured = overrides.FirstOrDefault(item => CommandText.Parse(item.BuiltInCommand!) == parsed) ??
            overrides.FirstOrDefault(item => CommandText.Parse(item.BuiltInCommand!) == new CommandText(parsed.Kind, ""));
        onMatched(configured);
        if (configured is null && parsed.Kind != CommandKind.Question)
            route?.Invoke(CommandHistoryLabel(parsed.Kind, target));
        if (configured is { ExePath.Length: > 0 } && CommandText.Parse(configured.BuiltInCommand!) == parsed)
            return await LaunchCustomAppAsync(configured);
        if (parsed.Kind == CommandKind.CloseApp)
            return await CloseRunningAppAsync(target);
        if (parsed.Kind == CommandKind.OpenBrowser)
            return OpenActiveTabInDefaultBrowser();
        if (parsed.Kind == CommandKind.SelectTab)
            return SelectNamedTab(target);
        if (parsed is { Kind: CommandKind.Open, Argument: "Steam" })
        {
            if (await TryBringRunningAppToFrontAsync("steam"))
                return null;
            return await StartSteamAsync();
        }

        if (parsed.Kind == CommandKind.StartGame)
            return await LaunchGameAsync(target);

        Uri destination;
        if (parsed is { Kind: CommandKind.Open, Argument: "YouTube" })
            destination = new Uri("https://www.youtube.com/");
        else if (parsed is { Kind: CommandKind.Open, Argument: "GitHub" })
            destination = new Uri("https://github.com/");
        else if (parsed.Kind == CommandKind.Open)
        {
            if (target.Length == 0)
                return "Укажи, какое приложение открыть.";
            if (await TryBringRunningAppToFrontAsync(target) || TryOpenStartMenuApp(target))
                return null;
            return $"Не нашла приложение «{target}». Проверь название.";
        }
        else
        {
            if (target.Length == 0)
            {
                return parsed.Kind switch
                {
                    CommandKind.Search => "Скажи, что искать: «Погугли погоду».",
                    CommandKind.Question => "Скажи, какой у тебя вопрос.",
                    _ => "Введи команду или вопрос."
                };
            }
            destination = new Uri(Google, "search?q=" + Uri.EscapeDataString(target));
        }

        if (parsed.Kind == CommandKind.Question)
        {
            if (allowSequences)
            {
                var similar = AppCommandNames.Match((settings.AppCommands ?? []).Where(item =>
                    item.BuiltInCommand is null && item.Steps is { Length: > 0 }), command, allowApproximate: true);
                if (similar.Count > 1)
                    return await RunChosenSequenceAsync(similar, onMatched);
            }
            route?.Invoke("Ответ Google");
            var answer = ShowGoogleAnswerAsync(destination, target);
            if (waitForAnswer)
                await answer;
            return null;
        }
        Show();
        Activate();
        await AddTabAsync(destination);
        return null;
    }

    private async Task ShowGoogleAnswerAsync(Uri destination, string question)
    {
        answerWindow?.Close();
        using var cancellation = new CancellationTokenSource();
        void OpenResults(Uri page)
        {
            ShowOverlay();
            _ = AddTabAsync(page);
        }
        var card = new AnswerWindow(() => OpenResults(destination));
        string displayQuestion = question.Length <= 160 ? question : question[..159] + "…";
        card.SetStatus($"Запрос · {displayQuestion}");
        answerWindow = card;
        card.Closed += (_, _) =>
        {
            cancellation.Cancel();
            nikaVoice.Stop();
            if (answerWindow == card)
                answerWindow = null;
        };
        card.Show();
        GoogleOverview? overview = null;
        using (var lookup = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token))
        {
            lookup.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                var environment = await GetBrowserEnvironmentAsync().WaitAsync(lookup.Token);
                overview = await GoogleAnswer.FindAsync(destination, environment, lookup.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or
                                          System.Runtime.InteropServices.COMException or System.Text.Json.JsonException)
            {
                System.Diagnostics.Debug.WriteLine(error.Message);
            }
        }
        if (cancellation.IsCancellationRequested)
            return;
        if (overview is null)
        {
            card.Close();
            OpenResults(destination);
            return;
        }

        card.SetStatus($"Запрос · {displayQuestion}\nИсточник · Обзор Google");
        if (overview.Source is { } source)
        {
            var sourceButton = card.AddSecondaryAction(_ =>
            {
                card.Close();
                OpenResults(source);
            });
            sourceButton.Content = "Открыть источник";
            sourceButton.ToolTip = source.Host;
        }
        card.SetAnswer(overview.Text, overview.Images);
        if (NikaVoiceEnabled.IsChecked == true && NikaVoiceVolume.Value > 0)
            await nikaVoice.SpeakAsync(overview.Text, NikaVoiceVolume.Value, duration =>
                card.CloseAfter(duration + TimeSpan.FromSeconds(2)));
        if (!cancellation.IsCancellationRequested && !card.HasCloseTimer)
            card.CloseAfter(TimeSpan.FromSeconds(15));
        await Task.Delay(Timeout.Infinite, cancellation.Token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private async Task<string?> LaunchCustomAppAsync(AppCommand command)
    {
        string path = command.ExePath;
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return $"Файл для «{command.Name}» недоступен. Проверь путь в настройках.";
        if (await TryBringRunningAppToFrontAsync(Path.GetFileNameWithoutExtension(path)))
            return null;
        try
        {
            using Process? app = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path)!
            });
            Hide();
            return null;
        }
        catch (Win32Exception)
        {
            return $"Не удалось запустить «{command.Name}».";
        }
    }

    private string? SelectNamedTab(string name)
    {
        if (name.Length == 0)
            return "Назови вкладку, которую нужно открыть.";
        var matches = tabTitles.Where(pair => pair.Value.Label.Text.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Key).ToArray();
        if (matches.Length != 1)
            return matches.Length == 0 ? $"Вкладка «{name}» не найдена." : $"Есть несколько вкладок «{name}». Переименуй нужную.";

        SettingsPanel.Visibility = Visibility.Collapsed;
        BrowserTabs.SelectedItem = matches[0];
        UpdateContentVisibility();
        ShowOverlay();
        return null;
    }

    private string? OpenActiveTabInDefaultBrowser()
    {
        if (!TryWebUri(ActiveBrowser?.CoreWebView2?.Source ?? string.Empty, out var address))
            return "Открой страницу во вкладке Ники и попробуй снова.";

        try
        {
            using Process? browser = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            Hide();
            return null;
        }
        catch (Win32Exception)
        {
            return "Не удалось открыть страницу в браузере Windows.";
        }
    }

    private SteamGamePicker? steamGamePicker;

    private async Task<string?> PickSteamGameAsync(IReadOnlyList<SteamGames.InstalledGame>? installed = null,
        string? heard = null, IReadOnlyList<SteamGames.InstalledGame>? suggestions = null)
    {
        if (steamGamePicker is { } existing)
        {
            existing.Activate();
            return "Окно выбора игры уже открыто.";
        }

        var picker = new SteamGamePicker(installed, heard, suggestions);
        var selection = new TaskCompletionSource<SteamGames.InstalledGame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.Closed += (_, _) =>
        {
            steamGamePicker = null;
            selection.TrySetResult(picker.SelectedGame);
        };
        picker.SetBinding(OpacityProperty, new System.Windows.Data.Binding(nameof(OverlayOpacity.Value))
        {
            Source = OverlayOpacity
        });

        steamGamePicker = picker;
        picker.Show();
        if (await selection.Task is not { } game || scenarioLifetime.IsCancellationRequested)
            return null;
        string? error = await OpenInstalledGameAsync(game);
        if (error is null && heard is not null && AppCommandNames.Normalize(heard) is { Length: > 0 } key &&
            key != AppCommandNames.Normalize(game.Name))
        {
            var aliases = new Dictionary<string, string>(settings.SteamGameAliases ?? new());
            aliases[key] = game.Id;
            settings = settings with { SteamGameAliases = aliases };
            SaveSettings();
        }
        return error;
    }

    private async Task<string?> LaunchGameAsync(string game)
    {
        game = game.Trim();
        if (game.Length == 0)
            return await PickSteamGameAsync();
        var installed = await Task.Run(SteamGames.ListInstalled);
        var (automatic, suggestions) = SteamGames.ResolveInstalled(installed, game, settings.SteamGameAliases);
        if (automatic is not null)
            return await OpenInstalledGameAsync(automatic);
        if (suggestions.Length == 0 &&
            await TryBringRunningAppToFrontAsync(game == "Counter-Strike 2" ? "cs2" : game))
            return null;
        return await PickSteamGameAsync(installed, game, suggestions);
    }

    private async Task<string?> OpenInstalledGameAsync(SteamGames.InstalledGame game)
    {
        string process = game.Id == "730" ? "cs2" : game.Name;
        return await TryBringRunningAppToFrontAsync(process) ? null : await StartSteamAsync(game.Id);
    }

    private async Task<string?> StartSteamAsync(string? gameId = null)
    {
        try
        {
            if (SteamGames.FindClient() is not { } executable)
                return "Не удалось найти Steam. Проверь, установлен ли он.";
            if (SteamGames.IsConfiguredToRunAsAdministrator(executable))
                return await StartSteamInAdminSessionAsync(gameId);
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable)!
            };
            if (gameId is null)
                start.ArgumentList.Add("steam://open/main");
            else
            {
                start.ArgumentList.Add("-applaunch");
                start.ArgumentList.Add(gameId);
            }
            try
            {
                Process.Start(start)?.Dispose();
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 740)
            {
                return await StartSteamInAdminSessionAsync(gameId);
            }
            Hide();
            return null;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return "Запуск Steam отменён в окне Windows.";
        }
        catch (Win32Exception)
        {
            return "Не удалось открыть Steam. Проверь, установлен ли он.";
        }
    }

    private async Task<string?> StartSteamInAdminSessionAsync(string? gameId)
    {
        uint id = gameId is null ? 0 : uint.Parse(gameId, System.Globalization.CultureInfo.InvariantCulture);
        int result = await adminSession.SendAsync(0, id);
        if (result != 0)
            return result == WindowClose.AccessDenied
                ? "Для запуска Steam подтверди права при следующем запуске Ники."
                : $"Не удалось открыть Steam. Код Windows: {result}.";
        Hide();
        return null;
    }

    private async Task<bool> TryBringRunningAppToFrontAsync(string name)
    {
        IntPtr window = FindRunningAppWindow(name);
        if (window == IntPtr.Zero)
            return false;

        if (IsIconic(window))
        {
            ShowWindowAsync(window, 9); // SW_RESTORE
            for (int i = 0; i < 10 && IsIconic(window); i++)
                await Task.Delay(40);
            if (IsIconic(window))
                return false;
        }

        bool overlayWasVisible = IsVisible;
        if (overlayWasVisible)
            Hide();
        if (SetForegroundWindow(window))
            return true;

        // Windows can reject focus requests from a background voice command.
        // Raise the window without stealing focus, then restore its original topmost setting.
        const int extendedStyle = -20;
        const int topmostStyle = 0x00000008;
        const uint flags = 0x0001 | 0x0002 | 0x0010 | 0x0040; // Keep size, position and focus. Show window.
        bool wasTopmost = (GetWindowLong(window, extendedStyle) & topmostStyle) != 0;
        if (SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, flags))
        {
            if (!wasTopmost)
                SetWindowPos(window, new IntPtr(-2), 0, 0, 0, 0, flags);
            return true;
        }
        if (overlayWasVisible)
            Show();
        return false;
    }

    private static IntPtr FindRunningAppWindow(string name)
    {
        IntPtr titleMatch = IntPtr.Zero;
        IntPtr processMatch = IntPtr.Zero;
        bool isSteam = name.Equals("steam", StringComparison.OrdinalIgnoreCase);
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero) // Skip owned popups.
                return true;
            GetWindowThreadProcessId(window, out uint processId);
            if (processId == 0 || processId == Environment.ProcessId)
                return true;
            var title = new StringBuilder(256);
            if (GetWindowText(window, title, title.Capacity) == 0)
                return true;
            try
            {
                using var process = Process.GetProcessById((int)processId);
                bool matchesTitle = title.ToString().Equals(name, StringComparison.OrdinalIgnoreCase);
                if (isSteam)
                {
                    if (matchesTitle && process.ProcessName is "steam" or "steamwebhelper")
                    {
                        titleMatch = window;
                        return false;
                    }
                }
                else if (matchesTitle)
                {
                    titleMatch = window;
                    return false;
                }
                else if (processMatch == IntPtr.Zero && process.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    processMatch = window;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // The application may have closed while its windows were being enumerated.
            }
            return true;
        }, IntPtr.Zero);
        return titleMatch != IntPtr.Zero ? titleMatch : processMatch;
    }

    private async Task<string?> CloseRunningAppAsync(string target, string? explicitPath = null)
    {
        if (string.IsNullOrWhiteSpace(target))
            return "Назови приложение, которое нужно закрыть.";

        var configured = explicitPath is null
            ? AppCommandNames.Match((settings.AppCommands ?? []).Where(item => item.ExePath.Length > 0), target, allowApproximate: true)
            : [];
        var chosen = await ChooseCommandAsync(configured);
        if (configured.Count > 0 && chosen is null)
            return null;

        string? expectedPath = explicitPath ?? chosen?.ExePath;
        string expectedName = expectedPath is null
            ? CommandText.GetCloseProcessName(target)
            : Path.GetFileNameWithoutExtension(expectedPath);
        if (expectedName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            expectedName = expectedName[..^4];
        string name = NormalizeAppName(expectedName);
        string spoken = NormalizeAppName(target);
        var matches = new List<(IntPtr Window, uint ProcessId, string Title, int Rank)>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero)
                return true;
            GetWindowThreadProcessId(window, out uint processId);
            if (processId == 0 || processId == Environment.ProcessId)
                return true;
            var title = new StringBuilder(512);
            if (GetWindowText(window, title, title.Capacity) == 0)
                return true;

            string caption = title.ToString();
            try
            {
                using var process = Process.GetProcessById((int)processId);
                string? exe = null;
                if (expectedPath is not null || NormalizeAppName(process.ProcessName) != name)
                {
                    try { exe = process.MainModule?.FileName; }
                    catch (Win32Exception) { }
                }
                int rank = 0;
                if (expectedPath is not null)
                {
                    if (exe?.Equals(expectedPath, StringComparison.OrdinalIgnoreCase) == true)
                        rank = 4;
                }
                else if (spoken.Length > 0 && NormalizeAppName(caption) == spoken)
                    rank = 4;
                else if (name.Length > 0 && NormalizeAppName(caption) == name &&
                         (NormalizeAppName(process.ProcessName) == name ||
                          (name == "steam" && process.ProcessName == "steamwebhelper")))
                    rank = 4;
                else if (name.Length > 0 && NormalizeAppName(process.ProcessName) == name)
                    rank = 3;
                else if (spoken.Length >= 4 &&
                    caption.Split([" - ", " — ", " | ", " – "], StringSplitOptions.RemoveEmptyEntries)
                        .Any(part => NormalizeAppName(part) == spoken))
                    rank = 2;
                else if (exe is not null && spoken.Length >= 4)
                {
                    var info = FileVersionInfo.GetVersionInfo(exe);
                    if (NormalizeAppName(info.ProductName ?? "") == spoken ||
                        NormalizeAppName(info.FileDescription ?? "") == spoken)
                        rank = 1;
                }
                if (rank > 0)
                    matches.Add((window, processId, caption, rank));
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException or IOException)
            {
                // The window or its executable may have disappeared during enumeration.
            }
            return true;
        }, IntPtr.Zero);

        if (matches.Count == 0)
            return $"Не нашла открытое окно «{target}». Назови заголовок окна или добавь приложение в «Мои команды».";
        int bestRank = matches.Max(match => match.Rank);
        var best = matches.Where(match => match.Rank == bestRank).ToArray();
        if (best.Length > 1)
            return $"Нашла несколько окон. Назови нужное точнее: {string.Join(" · ", best.Select(match => match.Title).Distinct().Take(4))}.";
        var selected = best[0];
        int result = WindowClose.Request(selected.Window, selected.ProcessId);
        if (result == WindowClose.AccessDenied)
            result = await adminSession.SendAsync(selected.Window.ToInt64(), selected.ProcessId);
        return result switch
        {
            0 => null,
            WindowClose.WindowUnavailable => $"Окно «{selected.Title}» уже закрыто или изменилось.",
            WindowClose.AccessDenied => $"Для закрытия окна «{selected.Title}» подтверди права при следующем запуске Ники.",
            _ => $"Не удалось закрыть окно «{selected.Title}». Код Windows: {result}."
        };
    }

    private bool TryOpenStartMenuApp(string name)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            string root = Environment.GetFolderPath(folder);
            if (!Directory.Exists(root))
                continue;

            var shortcuts = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            });
            try
            {
                foreach (string shortcut in shortcuts)
                {
                    if (!Path.GetFileNameWithoutExtension(shortcut).Equals(name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    using Process? app = Process.Start(new ProcessStartInfo(shortcut) { UseShellExecute = true });
                    Hide();
                    return true;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            {
                // Try the other Start menu if a shortcut or folder is inaccessible.
            }
        }
        return false;
    }

    private async void OpenBrowserTab(object sender, RoutedEventArgs e) => await AddTabAsync(Google);

    private async Task OpenMusicSearchSiteAsync(Uri destination)
    {
        ShowOverlay();
        await AddTabAsync(destination);
    }

    private void CloseBrowserTab(TabItem tab)
    {
        int index = BrowserTabs.Items.IndexOf(tab);
        bool wasSelected = ReferenceEquals(BrowserTabs.SelectedItem, tab);
        BrowserTabs.Items.Remove(tab);
        tabTitles.Remove(tab);
        (tab.Tag as WebView2CompositionControl)?.Dispose();
        if (wasSelected && BrowserTabs.Items.Count > 1)
            BrowserTabs.SelectedIndex = Math.Min(index, BrowserTabs.Items.Count - 2);
        UpdateContentVisibility();
    }

    private void KeepBrowserTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, BrowserTabs) && BrowserTabs.Items.Count > 1 &&
            ReferenceEquals(BrowserTabs.SelectedItem, NewTabSlot))
        {
            var previous = e.RemovedItems.OfType<TabItem>().FirstOrDefault(BrowserTabs.Items.Contains);
            BrowserTabs.SelectedItem = previous ?? BrowserTabs.Items[BrowserTabs.Items.Count - 2];
        }
        if (ReferenceEquals(e.Source, BrowserTabs))
        {
            if (BrowserContent is { } content)
                content.Content = (BrowserTabs.SelectedItem as TabItem)?.Tag;
            UpdateBrowserAddress();
        }
    }

    private WebView2CompositionControl? ActiveBrowser =>
        (BrowserTabs.SelectedItem as TabItem)?.Tag as WebView2CompositionControl;

    private void UpdateBrowserAddress()
    {
        if (BrowserAddress is { } address)
        {
            address.Text = ActiveBrowser?.Source?.AbsoluteUri ?? string.Empty;
            address.ToolTip = null;
        }
    }

    private void BrowserAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SubmitBrowserAddress();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            UpdateBrowserAddress();
        }
    }

    private void NavigateBrowserAddress(object sender, RoutedEventArgs e) => SubmitBrowserAddress();

    private void SubmitBrowserAddress()
    {
        if (ActiveBrowser?.CoreWebView2 is not { } browser)
            return;
        var address = BrowserAddress;

        string input = address.Text.Trim();
        if (input.Length == 0)
            return;
        if (!TryWebUri(input, out var uri) &&
            (input.Contains("://", StringComparison.Ordinal) || !TryWebUri("https://" + input, out uri)))
        {
            address.ToolTip = "Введите адрес страницы HTTP или HTTPS.";
            address.SelectAll();
            return;
        }
        address.ToolTip = null;
        browser.Navigate(uri.AbsoluteUri);
    }

    private void BrowserBack(object sender, RoutedEventArgs e)
    {
        if (ActiveBrowser?.CoreWebView2 is { CanGoBack: true } browser)
            browser.GoBack();
    }

    private void BrowserForward(object sender, RoutedEventArgs e)
    {
        if (ActiveBrowser?.CoreWebView2 is { CanGoForward: true } browser)
            browser.GoForward();
    }

    private Task<CoreWebView2Environment> GetBrowserEnvironmentAsync() =>
        // WebView2 can leave the pointer hidden when switching tabs after typing.
        browserEnvironment ??= CoreWebView2Environment.CreateAsync(options: new CoreWebView2EnvironmentOptions(
            additionalBrowserArguments: "--disable-features=HideCursorWhileTyping"), userDataFolder: Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoHelper", "Browser"));

    private async Task AddTabAsync(Uri destination)
    {
        BeginActivity();
        try
        {
            await CreateBrowserTabAsync(destination);
        }
        finally
        {
            EndActivity();
        }
    }

    private async Task CreateBrowserTabAsync(Uri destination)
    {
        var view = new WebView2CompositionControl();
        view.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler((_, args) =>
        {
            if (args.Cursor == Cursors.None)
            {
                args.Cursor = Cursors.Arrow;
                args.Handled = true;
            }
        }), handledEventsToo: true);
        var title = new TextBlock { Text = destination.Host, MaxWidth = 125, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Style = (Style)FindResource("NikaCloseButton"), Background = System.Windows.Media.Brushes.Transparent,
            Width = 22, Height = 22, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Закрыть вкладку" };
        AutomationProperties.SetName(close, "Закрыть вкладку");
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(title);
        header.Children.Add(close);
        var tab = new TabItem { Header = header, Tag = view, Style = (Style)FindResource("BrowserTab") };
        var titleState = new TabTitle(title);
        tabTitles.Add(tab, titleState);
        header.ToolTip = "Правый клик — переименовать вкладку";
        tab.PreviewMouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            RenameTab(tab, header, titleState);
        };
        close.Click += (_, _) => CloseBrowserTab(tab);
        BrowserTabs.Items.Insert(BrowserTabs.Items.Count - 1, tab);
        BrowserTabs.SelectedItem = tab;
        SettingsPanel.Visibility = Visibility.Collapsed;
        UpdateContentVisibility();

        try
        {
            var environment = await GetBrowserEnvironmentAsync();
            if (!BrowserTabs.Items.Contains(tab))
                return;
            await view.EnsureCoreWebView2Async(environment);
            if (!BrowserTabs.Items.Contains(tab))
                return;

            var browser = view.CoreWebView2;
            browser.Settings.IsWebMessageEnabled = false;
            browser.Settings.IsStatusBarEnabled = false;
            browser.SourceChanged += (_, _) =>
            {
                if (ReferenceEquals(ActiveBrowser, view))
                    UpdateBrowserAddress();
            };
            browser.DocumentTitleChanged += (_, _) =>
            {
                if (!titleState.Renamed && !string.IsNullOrWhiteSpace(browser.DocumentTitle))
                {
                    title.Text = browser.DocumentTitle;
                    title.ToolTip = browser.DocumentTitle;
                }
            };
            browser.NavigationStarting += (sender, args) => args.Cancel = !TryWebUri(args.Uri, out _);
            browser.NewWindowRequested += async (_, args) =>
            {
                args.Handled = true;
                if (args.IsUserInitiated && TryWebUri(args.Uri, out var link))
                    await AddTabAsync(link);
            };
            browser.Navigate(destination.AbsoluteUri);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException
                                   or InvalidOperationException or OperationCanceledException
                                   or UnauthorizedAccessException or IOException)
        {
            if (browserEnvironment?.IsFaulted == true)
                browserEnvironment = null;
            if (!BrowserTabs.Items.Contains(tab))
                return;
            tab.Tag = new TextBlock
            {
                Text = "Не удалось открыть вкладку. Проверь установку Microsoft Edge WebView2 Runtime.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(20)
            };
            if (ReferenceEquals(BrowserTabs.SelectedItem, tab))
                BrowserContent.Content = tab.Tag;
            view.Dispose();
        }
    }

    private void RenameTab(TabItem tab, StackPanel header, TabTitle title)
    {
        if (header.Children[0] is TextBox)
            return;
        var editor = new TextBox { Text = title.Label.Text, Width = 145, MaxLength = 80,
            Background = System.Windows.Media.Brushes.White };
        AutomationProperties.SetName(editor, "Новое название вкладки");
        void EndEdit()
        {
            if (header.Children.Contains(editor))
            {
                header.Children.Remove(editor);
                header.Children.Insert(0, title.Label);
            }
        }
        editor.LostKeyboardFocus += (_, _) => EndEdit();
        editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                EndEdit();
            }
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            string name = string.Join(' ', editor.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (name.Length == 0 || tabTitles.Any(pair => !ReferenceEquals(pair.Key, tab) &&
                pair.Value.Label.Text.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                var notice = new ToolTip { Content = name.Length == 0 ? "Введи название вкладки." : "Вкладка с таким названием уже есть.",
                    PlacementTarget = editor, IsOpen = true };
                editor.ToolTip = notice;
                editor.SelectAll();
                return;
            }
            title.Renamed = true;
            title.Label.Text = name;
            title.Label.ToolTip = name;
            EndEdit();
        };
        header.Children.Remove(title.Label);
        header.Children.Insert(0, editor);
        editor.Focus();
        editor.SelectAll();
    }

    private static bool TryWebUri(string value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) && parsed.Scheme is "https" or "http")
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelCommandQueue();
        clarificationWindow?.Close();
        applicationEventTimer.Stop();
        reminderTimer.Stop();
        reminders.Clear();
        scenarioLifetime.Cancel();
        if (PendingShutdown is { } pendingShutdown)
            RemoveReminder(pendingShutdown);
        steamGamePicker?.Close();
        telegram?.Dispose();
        notifications.Dispose();
        if (recording is { } session)
        {
            try
            {
                (recordingStop ??= session.StopAsync()).GetAwaiter().GetResult();
                session.WaitAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
                or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
        CloseReplay();
        voiceGeneration++;
        voiceLevelTimer.Stop();
        listenTimeout.Stop();
        voice?.Dispose();
        tray?.Dispose();
        chime.Dispose();
        qwenClosing = true;
        qwenPreparation?.Cancel();
        nikaVoice.Dispose();
        adminSession.Dispose();
        settingsSaveTimer.Stop();
        MusicPlayer.Dispose();
        SaveSettings();
        if (source is { IsDisposed: false })
        {
            foreach (int id in registeredShortcuts.Keys.ToArray())
                UnregisterShortcut(id);
            source.RemoveHook(HandleMessage);
        }
        request?.Close();
        avatar?.Close();
        foreach (TabItem tab in BrowserTabs.Items)
            (tab.Tag as WebView2CompositionControl)?.Dispose();
        BrowserTabs.Items.Clear();
        extendedHotkeys?.Dispose();
        base.OnClosed(e);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    private delegate bool EnumWindowCallback(IntPtr window, IntPtr state);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr state);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
