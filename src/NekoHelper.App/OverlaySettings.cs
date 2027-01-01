using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace NekoHelper.App;

internal sealed record Shortcut(Key Key, ModifierKeys Modifiers, Key Second = Key.None, Key Third = Key.None)
{
    // Read old profiles without turning a mixed binding into a keyboard-only command.
    [JsonPropertyName("MouseButton"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LegacyMouseButton { get; init; }

    [JsonIgnore]
    public bool Extended => Second != Key.None;
    [JsonIgnore]
    public IEnumerable<Key> Keys => new[] { Key, Second, Third }.Where(key => key != Key.None);
    public string Label => string.Join("+", Keys.Select(key => key.ToString())
        .Prepend(Modifiers == ModifierKeys.None ? "" : new ModifierKeysConverter().ConvertToInvariantString(Modifiers) ?? "")
        .Where(part => part.Length > 0));
}

internal sealed record OverlaySettings(Shortcut Request, Shortcut Overlay, double Opacity, bool ShowAvatar = true,
    double AvatarOpacity = 1, double AvatarSize = 84, bool VoiceEnabled = false, AppCommand[]? AppCommands = null,
    bool ChimeEnabled = true, double ChimeVolume = 0.25, string? MicrophoneId = null,
    bool NikaVoiceEnabled = true, double NikaVoiceVolume = 0.35, string? MusicFolder = null, double MusicVolume = 0.5,
    bool RememberSize = true, double WindowWidth = 840, double WindowHeight = 560, int RecordingQuality = 1,
    string[]? RecordingAudioInputs = null, string[]? RecordingApplications = null, bool RecordingAllApplications = false,
    int ReplayMinutes = 2, Shortcut? RecordShortcut = null, Shortcut? ReplayToggleShortcut = null,
    Shortcut? ReplaySaveShortcut = null, int RecordingMicrophoneLevel = 100, int RecordingAppLevel = 100,
    Dictionary<string, int>? RecordingAppLevels = null, string[]? ListeningPhrases = null,
    Dictionary<NikaMode, ModePreset>? ModePresets = null, ApplicationEventRule[]? ApplicationEvents = null, string? LastRenamedReplay = null,
    Dictionary<string, string>? SteamGameAliases = null, string[]? WakePhrases = null, bool VoiceWakeGreetingEnabled = true,
    bool SeparateRecordingAudioTracks = true, bool CaptureRecordingCursor = false, string RecordingCodec = "libx264", int RecordingFramesPerSecond = 30, Dictionary<string, string>? MusicTrackAliases = null,
    Shortcut? AvatarShortcut = null, bool UseQwenVoice = false, string? QwenProfilePath = null, bool UseDedicatedWake = true,
    Dictionary<string, MusicPlaybackPreference>? MusicPlayback = null, bool CommandHistoryEnabled = true,
    bool TelegramCommandRemoved = false, VoiceEngine SpeechEngine = VoiceEngine.TinyAsrOnly,
    int VoiceBoostDb = VoiceSignal.DefaultBoostDb)
{
    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoHelper", "overlay.json");

    public static OverlaySettings Load()
    {
        var defaults = new OverlaySettings(new(Key.X, ModifierKeys.Alt),
            new(Key.C, ModifierKeys.Alt), 0.90,
            AvatarSize: 100, VoiceEnabled: true, NikaVoiceVolume: 1, MusicVolume: 0.05,
            WindowWidth: 1066, WindowHeight: 751, RecordingAllApplications: true,
            SeparateRecordingAudioTracks: false, CaptureRecordingCursor: true,
            UseDedicatedWake: false, CommandHistoryEnabled: false);
        try
        {
            var settings = JsonSerializer.Deserialize<OverlaySettings>(File.ReadAllText(SettingsFile));
            if (settings is not { Opacity: >= 0.35 and <= 1 })
                return defaults;

            static Shortcut? KeyboardOnly(Shortcut? shortcut) =>
                shortcut is { LegacyMouseButton: 0, Key: not Key.None } ? shortcut : null;

            return settings with
            {
                Request = KeyboardOnly(settings.Request) ?? defaults.Request,
                Overlay = KeyboardOnly(settings.Overlay) ?? defaults.Overlay,
                AvatarShortcut = KeyboardOnly(settings.AvatarShortcut),
                RecordShortcut = KeyboardOnly(settings.RecordShortcut),
                ReplayToggleShortcut = KeyboardOnly(settings.ReplayToggleShortcut),
                ReplaySaveShortcut = KeyboardOnly(settings.ReplaySaveShortcut),
                AppCommands = settings.AppCommands?.Select(command =>
                    command.Binding is not null && KeyboardOnly(command.Binding) is null
                        ? command with { Binding = null } : command).ToArray()
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return defaults;
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        string temp = SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, SettingsFile, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}

internal sealed record AppCommand(string Name, string ExePath, string? BuiltInCommand = null, string[]? Responses = null,
    CommandStep[]? Steps = null, string[]? Phrases = null, Shortcut? Binding = null);

internal enum StepKind
{
    Open, Close, Tab, OpenExe, CloseExe, Volume, Music, Speak, Video, BuiltIn,
    PauseMusic, StopMusic, NextTrack, PreviousTrack, MusicLouder, MusicQuieter, ShowMusic,
    SelectTab, CloseTab, OpenInBrowser, SearchWeb, ShowOverlay, HideOverlay, Wait, Call, StartGame, SearchMusic, PlayTrack,
    StartRecording, StopRecording, ToggleRecording, StartReplay, StopReplay, ToggleReplay, SaveReplay, ShowNotification,
    SwitchMode, PickSteamGame, SetAvatarColor, SetNotifications, ScheduleReminder, ShowLastReplay, PlayCategory, RecognizeMusic, SendTelegramMessage, AddRecordingMarker, ShowRecordingMarkers,
    ShutdownComputer, CancelShutdown, MinimizeAllWindows, MinimizeFocusedWindow, CloseFocusedWindow, PauseVideo, ResumeVideo, ToggleVideo, SendTelegramSelection, ToggleMusicOrder
}
internal sealed record MusicPlaybackPreference(string? Track, bool Shuffle);

internal sealed record CommandStep(StepKind Kind, string Argument, bool ShowPlayer = false, NoticeOptions? Notification = null,
    bool SpeakTrackTitle = false, TelegramGroupTarget? TelegramGroup = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ConfirmTelegramSend = false);
internal sealed record TelegramGroupTarget(long AccountId, long Id, bool IsSupergroup, string Title);
