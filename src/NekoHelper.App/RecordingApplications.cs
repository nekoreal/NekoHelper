using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace NekoHelper.App;

internal sealed class RecordingAppSelection(bool enabledByDefault, IEnumerable<string> exceptions)
{
    private readonly HashSet<string> overrides = new(exceptions.Select(RecordingApplication.KeyFor), StringComparer.OrdinalIgnoreCase);
    public bool EnabledByDefault { get; } = enabledByDefault;
    public int OverrideCount => overrides.Count;
    public bool Includes(string name) => EnabledByDefault != overrides.Contains(name);
}

internal sealed record RecordingApplication(string Name, int[] ProcessIds, string DisplayName, string? WindowTitle)
{
    public bool Enabled { get; set; }
    public int Level { get; set; } = 100;
    public string Detail => WindowTitle ?? "Фоновое приложение";

    internal static string KeyFor(string name) =>
        name.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase) ? "steam" : name;

    public static RecordingApplication[] Find(bool audioSessionsOnly = false)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            return [];

        var audioProcesses = new HashSet<int>();
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                var sessions = device.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    using var session = sessions[i];
                    if (!session.IsSystemSoundsSession)
                        audioProcesses.Add((int)session.GetProcessID);
                }
            }
        }

        var processes = new List<(string Key, int Id, string? Title, string Label)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId)
                        continue;
                    bool hasAudio = audioProcesses.Contains(process.Id);
                    if (audioSessionsOnly && !hasAudio)
                        continue;
                    string name = process.ProcessName;
                    string key = KeyFor(name);
                    string? title = audioSessionsOnly ? null : process.MainWindowTitle.Trim();
                    if (string.IsNullOrEmpty(title) || name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                        title = null;
                    if (title is not null || hasAudio)
                        processes.Add((key, process.Id, title, audioSessionsOnly ? key : DisplayLabel(process, key)));
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }

        return processes.GroupBy(process => process.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var representative = group.OrderByDescending(process => process.Title is not null).First();
                return new RecordingApplication(group.Key, group.Select(process => process.Id).ToArray(),
                    representative.Label, representative.Title);
            })
            .OrderByDescending(app => app.WindowTitle is not null)
            .ThenBy(app => app.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static string DisplayLabel(Process process, string key)
    {
        if (key.Equals("steam", StringComparison.OrdinalIgnoreCase))
            return "Steam";
        if (key.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return "Проводник";
        try
        {
            var version = process.MainModule?.FileVersionInfo;
            return new[] { version?.FileDescription, version?.ProductName }
                .FirstOrDefault(label => !string.IsNullOrWhiteSpace(label))?.Trim() ?? key;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                   or NotSupportedException or System.IO.IOException)
        {
            return key;
        }
    }
}
