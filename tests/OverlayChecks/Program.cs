using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoHelper.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        if (args is ["mic", var preview])
        {
            CheckMicrophoneCard(preview);
            return;
        }
        var opacity = new Slider { Value = 1 };
        using var notices = new OverlayNotifications(opacity);
        var first = notices.BeginDownload("Название трека")!;
        var window = Window.GetWindow(first.Card)!;
        window.Opacity = 0;
        var cards = (StackPanel)window.Content;
        notices.Report(first, 66);
        notices.ShowReminder("Сделать перерыв", () => { });
        var cancelled = notices.BeginDownload("Отменено")!;
        var last = notices.BeginDownload("Следующее")!;
        notices.Dismiss(cancelled);
        if (cards.Children.Count != 2 || last.Card.Parent is not null)
            throw new InvalidOperationException("Expected two visible notices and one queued");
        foreach (Border card in cards.Children)
            card.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                { RoutedEvent = UIElement.MouseEnterEvent });
        window.UpdateLayout();
        var close = (Button)((DockPanel)first.Card.Child).Children[0];
        var path = FindIcon(close) ?? throw new InvalidOperationException("Close icon missing");
        var center = path.TranslatePoint(new Point(path.ActualWidth / 2, path.ActualHeight / 2), close);
        if (close.Visibility != Visibility.Visible || Math.Abs(center.X - close.ActualWidth / 2) > 0.6 ||
            Math.Abs(center.Y - close.ActualHeight / 2) > 0.6)
            throw new InvalidOperationException("Close icon is off center");
        if (args.Length == 1)
        {
            SavePreview(cards, args[0]);
        }
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!first.Dismissed || cards.Children.Count != 2 || last.Card.Parent != cards || cancelled.Card.Parent is not null)
            throw new InvalidOperationException("Dismissed notice reappeared or blocked the queue");
        notices.Finish(last, true);
        if (last.Progress.IsIndeterminate || last.Progress.IsVisible || last.Seconds is null)
            throw new InvalidOperationException("Finished notice is still animating");
        notices.SetEnabled(false);
        if (!last.Dismissed || window.IsVisible || cards.Children.Count != 0)
            throw new InvalidOperationException("Disabling notices failed to clear the window");
        Console.WriteLine("Notification layout, close, queue and cleanup OK");
    }

    private static void CheckMicrophoneCard(string file)
    {
        // Never show the main window. The microphone, tray and hotkeys start only on show.
        var window = new MainWindow();
        var slider = (Slider)window.FindName("VoiceBoost");
        var label = (TextBlock)window.FindName("VoiceBoostLabel");
        var card = (Border)((StackPanel)slider.Parent).Parent;
        if (label.Text.Length == 0 || slider.Minimum != 0 || slider.Maximum != VoiceSignal.MaximumBoostDb)
            throw new InvalidOperationException("The microphone setting is not initialized");
        ((StackPanel)card.Parent).Children.Remove(card);
        card.Margin = new Thickness(0);
        var meter = (ProgressBar)window.FindName("VoiceLevel");
        var panel = (DockPanel)meter.Parent;
        panel.Visibility = Visibility.Visible;
        meter.Value = -36;
        panel.Children.OfType<TextBlock>().Last().Text = "−36 дБ";
        var host = new Window
        {
            Content = card, Width = 430, SizeToContent = SizeToContent.Height, Opacity = 0,
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None,
            FontSize = window.FontSize, FontFamily = window.FontFamily
        };
        host.Show();
        host.UpdateLayout();
        SavePreview(card, file);
        if (slider.ActualWidth < 150 || meter.ActualWidth < 150)
            throw new InvalidOperationException($"Microphone controls do not fit: {slider.ActualWidth}, {meter.ActualWidth}, {panel.Visibility}");
        host.Close();
        Console.WriteLine("Microphone settings layout OK");
    }

    private static void SavePreview(FrameworkElement element, string file)
    {
        var render = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * 2),
            (int)Math.Ceiling(element.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        render.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(render));
        using var output = File.Create(file);
        encoder.Save(output);
    }

    private static System.Windows.Shapes.Path? FindIcon(DependencyObject node)
    {
        if (node is System.Windows.Shapes.Path icon)
            return icon;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindIcon(VisualTreeHelper.GetChild(node, i)) is { } child)
                return child;
        return null;
    }
}
