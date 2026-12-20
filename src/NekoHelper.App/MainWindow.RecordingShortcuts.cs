using System.Windows.Controls;
using System.Windows.Input;

namespace NekoHelper.App;

public partial class MainWindow
{
    private const int RecordHotkey = 4;
    private const int ReplayToggleHotkey = 5;
    private const int ReplaySaveHotkey = 6;
    private readonly HashSet<int> recordingHotkeys = [];

    private Shortcut RecordingShortcut(int id) => id switch
    {
        RecordHotkey => settings.RecordShortcut ?? new(Key.F9, ModifierKeys.Control | ModifierKeys.Alt),
        ReplayToggleHotkey => settings.ReplayToggleShortcut ?? new(Key.F10, ModifierKeys.Control | ModifierKeys.Alt),
        _ => settings.ReplaySaveShortcut ?? new(Key.F8, ModifierKeys.Control | ModifierKeys.Alt)
    };

    private TextBox RecordingShortcutFieldFor(int id) => id switch
    {
        RecordHotkey => RecordingShortcutField,
        ReplayToggleHotkey => ReplayToggleShortcutField,
        _ => ReplaySaveShortcutField
    };

    private void RegisterRecordingHotkeys()
    {
        for (int id = RecordHotkey; id <= ReplaySaveHotkey; id++)
        {
            if (RegisterShortcut(id, RecordingShortcut(id)))
                recordingHotkeys.Add(id);
            UpdateRecordingShortcutLabel(id);
        }
    }

    private void UpdateRecordingShortcutLabel(int id)
    {
        string label = RecordingShortcut(id).Label;
        RecordingShortcutFieldFor(id).Text = recordingHotkeys.Contains(id) ? label : $"{label} (недоступно)";
    }

    private void ChangeRecordingShortcut(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { Tag: string tag } || !int.TryParse(tag, out int id) ||
            !TryReadShortcut(e, out var candidate))
            return;
        if (candidate == RecordingShortcut(id) && recordingHotkeys.Contains(id))
            return;
        if (candidate == settings.Request || candidate == settings.Overlay ||
            Enumerable.Range(RecordHotkey, 3).Any(other => other != id && candidate == RecordingShortcut(other)))
        {
            SettingsStatus.Text = "Это сочетание уже назначено другому действию.";
            return;
        }

        if (recordingHotkeys.Remove(id) && source is { IsDisposed: false })
            UnregisterHotKey(source.Handle, id);
        if (RegisterShortcut(id, candidate))
        {
            recordingHotkeys.Add(id);
            settings = id switch
            {
                RecordHotkey => settings with { RecordShortcut = candidate },
                ReplayToggleHotkey => settings with { ReplayToggleShortcut = candidate },
                _ => settings with { ReplaySaveShortcut = candidate }
            };
            SettingsStatus.Text = SaveSettings() ? "Сочетание сохранено." : "Не удалось сохранить сочетание.";
        }
        else
        {
            if (RegisterShortcut(id, RecordingShortcut(id)))
                recordingHotkeys.Add(id);
            SettingsStatus.Text = "Windows не приняла сочетание. Попробуй другое.";
        }
        UpdateRecordingShortcutLabel(id);
    }
}
