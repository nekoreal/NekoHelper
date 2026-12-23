using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NekoHelper.App;

public partial class MainWindow
{
    private const int RecordHotkey = 4;
    private const int ReplayToggleHotkey = 5;
    private const int ReplaySaveHotkey = 6;
    private readonly Dictionary<int, Shortcut> registeredShortcuts = [];
    private readonly Dictionary<int, AppCommand> commandHotkeys = [];
    private int nextCommandHotkey = 100;
    private ExtendedHotkeys? extendedHotkeys;
    private bool runningHotkeyCommand;
    private Shortcut? draftCommandShortcut;
    private readonly HashSet<Key> capturedKeys = [];
    private ModifierKeys capturedModifiers;

    private Shortcut BuiltInShortcut(int id) => id switch
    {
        RequestHotkey => settings.Request,
        OverlayHotkey => settings.Overlay,
        AvatarHotkey => settings.AvatarShortcut ?? new(Key.A, ModifierKeys.Control | ModifierKeys.Alt),
        RecordHotkey => settings.RecordShortcut ?? new(Key.F9, ModifierKeys.Control | ModifierKeys.Alt),
        ReplayToggleHotkey => settings.ReplayToggleShortcut ?? new(Key.F10, ModifierKeys.Control | ModifierKeys.Alt),
        _ => settings.ReplaySaveShortcut ?? new(Key.F8, ModifierKeys.Control | ModifierKeys.Alt)
    };

    private TextBox BuiltInShortcutField(int id) => id switch
    {
        RequestHotkey => RequestShortcut,
        OverlayHotkey => OverlayShortcut,
        AvatarHotkey => AvatarShortcutField,
        RecordHotkey => RecordingShortcutField,
        ReplayToggleHotkey => ReplayToggleShortcutField,
        _ => ReplaySaveShortcutField
    };

    private bool EditingShortcut => IsActive && Keyboard.FocusedElement is TextBox { Tag: "Hotkey" };

    private void InitializeShortcutCapture()
    {
        foreach (var field in Enumerable.Range(RequestHotkey, ReplaySaveHotkey)
                     .Select(BuiltInShortcutField).Append(CommandShortcutField))
        {
            field.PreviewKeyDown += ReadShortcutKeyDown;
            field.PreviewKeyUp += ReadShortcutKeyUp;
            field.PreviewMouseDown += ReadShortcutMouseDown;
            field.LostKeyboardFocus += ResetShortcutCapture;
        }
    }

    private void InitializeHotkeys()
    {
        for (int id = RequestHotkey; id <= ReplaySaveHotkey; id++)
            RegisterShortcut(id, BuiltInShortcut(id));
        foreach (var command in settings.AppCommands ?? [])
            if (command.Binding is { } binding && FindFreeCommandHotkey() is int id && RegisterShortcut(id, binding))
                commandHotkeys[id] = command;
        UpdateShortcutLabels();
    }

    private bool RegisterShortcut(int id, Shortcut shortcut)
    {
        if (source is not { IsDisposed: false } ||
            registeredShortcuts.Values.Any(other => ShortcutsOverlap(other, shortcut)))
            return false;
        extendedHotkeys ??= new(() => EditingShortcut, pressed => Dispatcher.BeginInvoke(() => DispatchHotkey(pressed)));
        bool registered = shortcut.Extended ? extendedHotkeys.Register(id, shortcut) :
            RegisterHotKey(source.Handle, id, (uint)shortcut.Modifiers | 0x4000, (uint)KeyInterop.VirtualKeyFromKey(shortcut.Key));
        if (registered)
            registeredShortcuts.Add(id, shortcut);
        return registered;
    }

    private void UnregisterShortcut(int id)
    {
        commandHotkeys.Remove(id);
        if (!registeredShortcuts.Remove(id, out var shortcut))
            return;
        if (shortcut.Extended)
            extendedHotkeys?.Remove(id);
        else if (source is { IsDisposed: false })
            UnregisterHotKey(source.Handle, id);
    }

    private static bool ShortcutsOverlap(Shortcut first, Shortcut second) =>
        first.Modifiers == second.Modifiers && first.MouseButton == second.MouseButton &&
        (!first.Keys.Except(second.Keys).Any() || !second.Keys.Except(first.Keys).Any());

    private void UpdateShortcutLabels()
    {
        for (int id = RequestHotkey; id <= ReplaySaveHotkey; id++)
        {
            string label = BuiltInShortcut(id).Label;
            BuiltInShortcutField(id).Text = registeredShortcuts.ContainsKey(id) ? label : $"{label} (недоступно)";
        }
        AvatarShortcutHint.Text = $"{AvatarShortcutField.Text} — показать или скрыть аватар";
        string request = registeredShortcuts.ContainsKey(RequestHotkey) ? $"{RequestShortcut.Text} — панель" : "Клавиша панели недоступна";
        string overlay = registeredShortcuts.ContainsKey(OverlayHotkey) ? $"{OverlayShortcut.Text} — оверлей" : "Клавиша оверлея недоступна";
        ShortcutStatus.Text = $"{request} · {overlay}";
    }

    private void ReadShortcutKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab && capturedKeys.Count == 0 &&
            (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.None)
            return;
        e.Handled = true;
        if (key == Key.Escape)
        {
            capturedKeys.Clear();
            return;
        }
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            if (capturedKeys.Count > 0)
                capturedModifiers = Keyboard.Modifiers;
            return;
        }
        if (e.IsRepeat || KeyInterop.VirtualKeyFromKey(key) == 0)
            return;
        capturedKeys.Add(key);
        capturedModifiers = Keyboard.Modifiers;
    }

    private void ReadShortcutKeyUp(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!capturedKeys.Contains(key))
            return;
        e.Handled = true;
        FinishShortcutCapture((TextBox)sender, mouseButton: 0);
    }

    private void ReadShortcutMouseDown(object sender, MouseButtonEventArgs e)
    {
        int button = e.ChangedButton switch { MouseButton.XButton1 => 1, MouseButton.XButton2 => 2, _ => 0 };
        var field = (TextBox)sender;
        if (button == 0 || !field.IsKeyboardFocused)
            return;
        e.Handled = true;
        capturedModifiers = Keyboard.Modifiers;
        FinishShortcutCapture(field, button);
    }

    private void ResetShortcutCapture(object sender, KeyboardFocusChangedEventArgs e) => capturedKeys.Clear();

    private void FinishShortcutCapture(TextBox field, int mouseButton)
    {
        Key[] keys = capturedKeys.OrderBy(key => key).ToArray();
        capturedKeys.Clear();
        var status = field == CommandShortcutField ? AppCommandStatus : SettingsStatus;
        if (keys.Length > 3 || mouseButton == 0 && keys.Length == 1 && capturedModifiers == ModifierKeys.None &&
            keys[0] is not (>= Key.F1 and <= Key.F24))
        {
            status.Text = "Зажми до трёх клавиш вместе, используй Ctrl, Alt, Shift, Win, F1–F24 или боковую кнопку мыши.";
            return;
        }
        var candidate = new Shortcut(keys.ElementAtOrDefault(0), capturedModifiers,
            keys.ElementAtOrDefault(1), keys.ElementAtOrDefault(2), mouseButton);
        if (field == CommandShortcutField)
        {
            draftCommandShortcut = candidate;
            field.Text = candidate.Label;
            status.Text = "Сохрани команду, чтобы применить сочетание.";
            return;
        }

        int id = Enumerable.Range(RequestHotkey, ReplaySaveHotkey).First(item => BuiltInShortcutField(item) == field);
        var previous = BuiltInShortcut(id);
        if (candidate == previous && registeredShortcuts.ContainsKey(id))
            return;
        if (HasShortcutConflict(candidate, id, null))
        {
            status.Text = "Это сочетание пересекается с другим назначением.";
            return;
        }
        UnregisterShortcut(id);
        if (!RegisterShortcut(id, candidate))
        {
            RegisterShortcut(id, previous);
            status.Text = "Не удалось зарегистрировать сочетание. Попробуй другое.";
            UpdateShortcutLabels();
            return;
        }
        settings = id switch
        {
            RequestHotkey => settings with { Request = candidate },
            OverlayHotkey => settings with { Overlay = candidate },
            AvatarHotkey => settings with { AvatarShortcut = candidate },
            RecordHotkey => settings with { RecordShortcut = candidate },
            ReplayToggleHotkey => settings with { ReplayToggleShortcut = candidate },
            _ => settings with { ReplaySaveShortcut = candidate }
        };
        status.Text = SaveSettings() ? "Сочетание сохранено." : "Не удалось сохранить сочетание.";
        UpdateShortcutLabels();
    }

    private bool HasShortcutConflict(Shortcut candidate, int? exceptBuiltIn, AppCommand? exceptCommand) =>
        Enumerable.Range(RequestHotkey, ReplaySaveHotkey).Any(id => id != exceptBuiltIn && ShortcutsOverlap(candidate, BuiltInShortcut(id))) ||
        (settings.AppCommands ?? []).Any(command => command != exceptCommand && command.Binding is { } binding && ShortcutsOverlap(candidate, binding));

    private void SetCommandShortcutDraft(AppCommand? command)
    {
        draftCommandShortcut = command?.Binding;
        CommandShortcutField.Text = draftCommandShortcut?.Label ?? "Без сочетания";
        if (command?.Binding is not null && !commandHotkeys.ContainsValue(command))
            CommandShortcutField.Text += " (недоступно)";
    }

    private void ClearCommandShortcut(object sender, RoutedEventArgs e)
    {
        SetCommandShortcutDraft(null);
        AppCommandStatus.Text = "Сохрани команду, чтобы снять сочетание.";
    }

    private int? FindFreeCommandHotkey()
    {
        for (int attempt = 100; attempt <= 0xBFFF; attempt++)
        {
            int id = nextCommandHotkey++;
            if (nextCommandHotkey > 0xBFFF)
                nextCommandHotkey = 100;
            if (!registeredShortcuts.ContainsKey(id))
                return id;
        }
        return null;
    }

    private bool UpdateCommandHotkey(AppCommand? previous, AppCommand? changed)
    {
        int oldId = commandHotkeys.FirstOrDefault(pair => pair.Value == previous).Key;
        if (changed?.Binding is not { } binding)
        {
            UnregisterShortcut(oldId);
            return true;
        }
        if (HasShortcutConflict(binding, null, previous))
        {
            AppCommandStatus.Text = "Это сочетание пересекается с другим назначением.";
            return false;
        }
        if (oldId != 0 && previous?.Binding == binding)
        {
            commandHotkeys[oldId] = changed;
            return true;
        }
        bool replacingOverlap = oldId != 0 && previous?.Binding is { } oldBinding && ShortcutsOverlap(oldBinding, binding);
        if (replacingOverlap)
            UnregisterShortcut(oldId);
        if (FindFreeCommandHotkey() is not int newId || !RegisterShortcut(newId, binding))
        {
            if (replacingOverlap && RegisterShortcut(oldId, previous!.Binding!))
                commandHotkeys[oldId] = previous;
            AppCommandStatus.Text = "Не удалось зарегистрировать сочетание. Попробуй другое.";
            return false;
        }
        UnregisterShortcut(oldId);
        commandHotkeys[newId] = changed;
        return true;
    }

    private bool DispatchHotkey(int id)
    {
        if (EditingShortcut || !registeredShortcuts.ContainsKey(id) || scenarioLifetime.IsCancellationRequested)
            return false;
        switch (id)
        {
            case RequestHotkey: ShowRequest(); break;
            case OverlayHotkey: if (IsVisible) Hide(); else ShowOverlay(); break;
            case AvatarHotkey: ToggleAvatar(); break;
            case RecordHotkey: SetRecording(recording is null); break;
            case ReplayToggleHotkey: SetReplay(replayCapture is null); break;
            case ReplaySaveHotkey: _ = SaveReplayAsync(""); break;
            default:
                if (commandHotkeys.TryGetValue(id, out var command))
                    _ = RunHotkeyCommandAsync(command);
                break;
        }
        return true;
    }

    private async Task RunHotkeyCommandAsync(AppCommand command)
    {
        if (runningHotkeyCommand || commandQueue is not null)
            return;
        runningHotkeyCommand = true;
        var previousWindowTarget = focusedCommandWindow.Value;
        focusedCommandWindow.Value = (true, CaptureFocusedWindow());
        BeginActivity();
        try
        {
            if (await RunCommandStepsAsync(GetEditableSteps(command), "") is { } message)
                notifications.Show(message, new NoticeOptions());
        }
        finally
        {
            focusedCommandWindow.Value = previousWindowTarget;
            EndActivity();
            runningHotkeyCommand = false;
        }
    }
}
