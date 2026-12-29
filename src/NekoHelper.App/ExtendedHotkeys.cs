using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace NekoHelper.App;

internal sealed class ExtendedHotkeys : IDisposable
{
    private const int WhKeyboardLl = 13;
    private sealed record Binding(int Id, ModifierKeys Modifiers, int[] Keys);

    private readonly Dictionary<int, Binding> bindings = [];
    private readonly HashSet<int> consumed = [];
    private readonly Action<int> dispatch;
    private readonly Dispatcher pump;
    private readonly Thread thread;
    private volatile bool editing;
    private bool disposed;
    private readonly Hook keyboardCallback;
    private nint keyboardHook;

    // Only chords with multiple non-modifier keys need a keyboard hook.
    // Windows waits for that hook, so keep its thread independent of the UI.
    public ExtendedHotkeys(Action<int> dispatch)
    {
        this.dispatch = dispatch;
        keyboardCallback = OnKeyboard;
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        thread = new Thread(() =>
        {
            try { ready.SetResult(Dispatcher.CurrentDispatcher); }
            catch (Exception error)
            {
                ready.SetException(error);
                return;
            }
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Nika hotkeys" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        pump = ready.Task.GetAwaiter().GetResult();
    }

    public bool Editing { set => editing = value; }

    public bool Register(int id, Shortcut shortcut)
    {
        int[] keys = shortcut.Keys.Select(KeyInterop.VirtualKeyFromKey).ToArray();
        if (keys.Length < 2 || keys.Contains(0))
            return false;
        return pump.Invoke(() => Install(new Binding(id, shortcut.Modifiers, keys)));
    }

    private bool Install(Binding binding)
    {
        if (keyboardHook == 0)
            keyboardHook = SetWindowsHookEx(WhKeyboardLl, keyboardCallback, GetModuleHandle(null), 0);
        if (keyboardHook == 0)
            return false;
        bindings.Add(binding.Id, binding);
        return true;
    }

    public void Remove(int id) => pump.Invoke(() =>
    {
        if (bindings.Remove(id) && bindings.Count == 0)
            ReleaseHook();
    });

    private void ReleaseHook()
    {
        if (keyboardHook != 0)
            UnhookWindowsHookEx(keyboardHook);
        keyboardHook = 0;
        consumed.Clear();
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code == 0 && message is 0x100 or 0x101 or 0x104 or 0x105 &&
            (Marshal.ReadInt32(data, 8) & 0x10) == 0 &&
            Handle(Marshal.ReadInt32(data), message is 0x100 or 0x104))
            return 1;
        return CallNextHookEx(0, code, message, data);
    }

    private bool Handle(int key, bool pressed)
    {
        if (!pressed)
            return consumed.Remove(key);
        if (consumed.Contains(key))
            return true;
        if (editing)
            return false;

        ModifierKeys? modifiers = null;
        foreach (var binding in bindings.Values)
        {
            if (!binding.Keys.AsSpan().Contains(key) ||
                binding.Modifiers != (modifiers ??= CurrentModifiers()) || !OtherKeysDown(binding.Keys, key))
                continue;
            consumed.Add(key);
            dispatch(binding.Id);
            return true;
        }
        return false;
    }

    private static bool OtherKeysDown(int[] keys, int pressed)
    {
        foreach (int key in keys)
            if (key != pressed && !IsDown(key))
                return false;
        return true;
    }

    private static ModifierKeys CurrentModifiers() =>
        (IsDown(0x10) ? ModifierKeys.Shift : 0) | (IsDown(0x11) ? ModifierKeys.Control : 0) |
        (IsDown(0x12) ? ModifierKeys.Alt : 0) | (IsDown(0x5B) || IsDown(0x5C) ? ModifierKeys.Windows : 0);

    private static bool IsDown(int key) => GetAsyncKeyState(key) < 0;

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        pump.Invoke(() =>
        {
            bindings.Clear();
            ReleaseHook();
            pump.BeginInvokeShutdown(DispatcherPriority.Send);
        });
        thread.Join();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint Hook(int code, nint message, nint data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SetWindowsHookEx(int type, Hook callback, nint module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
