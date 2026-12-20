using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace NekoHelper.App;

internal sealed class RecordingAppSelection(bool enabledByDefault, IEnumerable<string> exceptions)
{
    private readonly HashSet<string> overrides = new(exceptions, StringComparer.OrdinalIgnoreCase);
    public bool EnabledByDefault { get; } = enabledByDefault;
    public int OverrideCount => overrides.Count;
    public bool Includes(string name) => EnabledByDefault != overrides.Contains(name);
}

internal sealed record RecordingApplication(string Name, int[] ProcessIds)
{
    public bool Enabled { get; set; }
    public int Level { get; set; } = 100;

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

        var processes = new List<(string Name, int Id, bool HasWindow)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId)
                        continue;
                    bool hasWindow = process.MainWindowHandle != 0;
                    if ((!audioSessionsOnly && hasWindow) || audioProcesses.Contains(process.Id))
                        processes.Add((process.ProcessName, process.Id, hasWindow));
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }

        return processes.GroupBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(group =>
            {
                var windows = audioSessionsOnly ? [] : group.Where(process => process.HasWindow).ToArray();
                return new RecordingApplication(group.Key,
                    (windows.Length > 0 ? windows.AsEnumerable() : group).Select(process => process.Id).ToArray());
            })
            .ToArray();
    }
}
