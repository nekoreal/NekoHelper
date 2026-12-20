using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace NekoHelper.App;

internal sealed class AdminSession : IDisposable
{
    private NamedPipeServerStream? pipe;
    private Process? helper;
    private bool connected;
    private readonly SemaphoreSlim gate = new(1);

    public async Task StartAsync()
    {
        if (Environment.ProcessPath is not { } executable)
            return;

        string name = $"NekoHelper-{Guid.NewGuid():N}";
        var connection = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        pipe = connection;
        try
        {
            var start = WindowClose.CreateElevatedStart(executable);
            start.ArgumentList.Add("--admin-session");
            start.ArgumentList.Add(name);
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            helper = await Task.Run(() => Process.Start(start));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await connection.WaitForConnectionAsync(timeout.Token);
            connected = helper is not null && GetNamedPipeClientProcessId(connection.SafePipeHandle, out uint client) && client == helper.Id;
            if (!connected)
                Dispose();
        }
        catch (Exception error) when (error is Win32Exception or IOException or OperationCanceledException or ObjectDisposedException)
        {
            Dispose();
        }
    }

    public async Task<int> SendAsync(long window, uint argument)
    {
        await gate.WaitAsync();
        try
        {
            if (!connected || pipe is not { IsConnected: true } connection)
                return WindowClose.AccessDenied;
            byte[] request = new byte[12];
            BitConverter.TryWriteBytes(request, window);
            BitConverter.TryWriteBytes(request.AsSpan(8), argument);
            byte[] response = new byte[4];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await connection.WriteAsync(request, timeout.Token);
            await connection.ReadExactlyAsync(response, timeout.Token);
            return BitConverter.ToInt32(response);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
        {
            Dispose();
            return WindowClose.AccessDenied;
        }
        finally
        {
            gate.Release();
        }
    }

    public static void Run(string name, uint parent)
    {
        FreeConsole();
        using var connection = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None);
        try
        {
            connection.Connect(5000);
            if (!GetNamedPipeServerProcessId(connection.SafePipeHandle, out uint server) || server != parent)
                return;
            string? steam = SteamGames.FindClient();
            using var reader = new BinaryReader(connection, System.Text.Encoding.UTF8, leaveOpen: true);
            using var writer = new BinaryWriter(connection, System.Text.Encoding.UTF8, leaveOpen: true);
            while (true)
            {
                long handle = reader.ReadInt64();
                uint argument = reader.ReadUInt32();
                int result = handle == 0 ? StartSteam(steam, argument) : WindowClose.Request(new IntPtr(handle), argument);
                writer.Write(result);
                writer.Flush();
            }
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
        }
    }

    private static int StartSteam(string? executable, uint game)
    {
        if (executable is null)
            return 2;
        try
        {
            var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)! };
            if (game == 0)
                start.ArgumentList.Add("steam://open/main");
            else
            {
                start.ArgumentList.Add("-applaunch");
                start.ArgumentList.Add(game.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            Process.Start(start)?.Dispose();
            return 0;
        }
        catch (Win32Exception error)
        {
            return error.NativeErrorCode;
        }
    }

    public void Dispose()
    {
        connected = false;
        pipe?.Dispose();
        pipe = null;
        helper?.Dispose();
        helper = null;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();
}
