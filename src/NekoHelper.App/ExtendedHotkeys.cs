using System.Runtime.InteropServices;
using System.Windows.Input;

namespace NekoHelper.App;

internal sealed class ExtendedHotkeys(Func<bool> editing, Action<int> dispatch) : IDisposable
{
    private sealed record Binding(int Id, ModifierKeys Modifiers, int[] Keys, int MouseButton);

    private readonly Dictionary<int, Binding> bindings = [];
    private readonly HashSet<int> consumed = [];
    private Hook? keyboardCallback;
    private Hook? mouseCallback;
    private nint keyboardHook;
    private nint mouseHook;

    public bool Register(int id, Shortcut shortcut)
    {
        int[] keys = shortcut.Keys.Select(KeyInterop.VirtualKeyFromKey).ToArray();
        if (keys.Contains(0) || shortcut.MouseButton is < 0 or > 2 || (shortcut.MouseButton == 0 && keys.Length < 2))
            return false;
        if (shortcut.MouseButton != 0)
        {
            mouseCallback ??= OnMouse;
            if (mouseHook == 0)
                mouseHook = SetWindowsHookEx(14, mouseCallback, GetModuleHandle(null), 0);
            if (mouseHook == 0)
                return false;
        }
        else
        {
            keyboardCallback ??= OnKeyboard;
            if (keyboardHook == 0)
                keyboardHook = SetWindowsHookEx(13, keyboardCallback, GetModuleHandle(null), 0);
            if (keyboardHook == 0)
                return false;
        }
        bindings.Add(id, new(id, shortcut.Modifiers, keys, shortcut.MouseButton));
        return true;
    }

    public bool Remove(int id) => bindings.Remove(id);

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code == 0 && message is 0x100 or 0x101 or 0x104 or 0x105 &&
            (Marshal.ReadInt32(data, 8) & 0x10) == 0 &&
            Handle(Marshal.ReadInt32(data), message is 0x100 or 0x104, mouseButton: 0))
            return 1;
        return CallNextHookEx(0, code, message, data);
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code == 0 && message is 0x20B or 0x20C && (Marshal.ReadInt32(data, 12) & 1) == 0)
        {
            int button = Marshal.ReadInt32(data, 8) >> 16;
            if (button is 1 or 2 && Handle(0x04 + button, message == 0x20B, button))
                return 1;
        }
        return CallNextHookEx(0, code, message, data);
    }

    private bool Handle(int key, bool pressed, int mouseButton)
    {
        if (!pressed)
            return consumed.Remove(key);
        if (consumed.Contains(key))
            return true;
        if (editing())
            return false;

        foreach (var binding in bindings.Values)
        {
            if (binding.MouseButton != mouseButton || mouseButton == 0 && !binding.Keys.Contains(key) ||
                binding.Modifiers != CurrentModifiers() || !binding.Keys.All(other => other == key || IsDown(other)))
                continue;
            consumed.Add(key);
            dispatch(binding.Id);
            return true;
        }
        return false;
    }

    private static ModifierKeys CurrentModifiers() =>
        (IsDown(0x10) ? ModifierKeys.Shift : 0) | (IsDown(0x11) ? ModifierKeys.Control : 0) |
        (IsDown(0x12) ? ModifierKeys.Alt : 0) | (IsDown(0x5B) || IsDown(0x5C) ? ModifierKeys.Windows : 0);

    private static bool IsDown(int key) => GetAsyncKeyState(key) < 0;

    public void Dispose()
    {
        if (keyboardHook != 0)
            UnhookWindowsHookEx(keyboardHook);
        if (mouseHook != 0)
            UnhookWindowsHookEx(mouseHook);
        keyboardHook = mouseHook = 0;
        bindings.Clear();
        consumed.Clear();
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
