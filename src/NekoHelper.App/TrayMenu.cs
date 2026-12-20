using System.Drawing;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace NekoHelper.App;

internal sealed class TrayMenu : IDisposable
{
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly Forms.NotifyIcon icon;
    private readonly Icon artwork;

    public TrayMenu(Action showOverlay, Action showRequest, Action toggleAvatar, Action exit)
    {
        artwork = LoadIcon();
        menu.Items.Add("Открыть панель", null, (_, _) => showOverlay());
        menu.Items.Add("Открыть запрос", null, (_, _) => showRequest());
        menu.Items.Add("Показать или скрыть аватар", null, (_, _) => toggleAvatar());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => exit());
        icon = new Forms.NotifyIcon { Icon = artwork, Text = "Ника", ContextMenuStrip = menu, Visible = true };
        icon.DoubleClick += (_, _) => showOverlay();
    }

    private static Icon LoadIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(new Uri("Assets/nika-avatar.png", UriKind.Relative));
        if (resource is null)
            return (Icon)SystemIcons.Application.Clone();
        using var stream = resource.Stream;
        using var original = new Bitmap(stream);
        using var scaled = new Bitmap(original, 32, 32);
        IntPtr handle = scaled.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        menu.Dispose();
        artwork.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
