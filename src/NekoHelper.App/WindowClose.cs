using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace NekoHelper.App;

internal static class WindowClose
{
    public const int AccessDenied = 5;
    public const int WindowUnavailable = 1400;
    private const uint CloseMessage = 0x0010;

    public static ProcessStartInfo CreateElevatedStart(string executable)
    {
        string? assembly = Assembly.GetEntryAssembly()?.Location;
        string dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet.exe"));
        bool useDotnet = !string.IsNullOrEmpty(assembly) && File.Exists(dotnet);
        var start = new ProcessStartInfo(useDotnet ? dotnet : executable)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (useDotnet)
            start.ArgumentList.Add(assembly!);
        return start;
    }

    public static int Request(IntPtr window, uint expectedProcess)
    {
        if (window == IntPtr.Zero || expectedProcess == 0 ||
            GetWindowThreadProcessId(window, out uint owner) == 0 || owner != expectedProcess)
            return WindowUnavailable;
        return PostMessage(window, CloseMessage, IntPtr.Zero, IntPtr.Zero) ? 0 : Marshal.GetLastWin32Error();
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
