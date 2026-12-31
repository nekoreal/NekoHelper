using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace NekoHelper.App;

internal enum NoticeColor { Neutral, Green, Blue, Amber, Red, Purple }

internal sealed record NoticeOptions(NoticeColor Color = NoticeColor.Neutral, int Seconds = 5, int? OpacityPercent = null);

internal sealed class OverlayNotifications(Slider overlayOpacity) : IDisposable
{
    internal sealed class Notice(Border card, TextBlock heading, ProgressBar progress)
    {
        public Border Card { get; } = card;
        public TextBlock Heading { get; } = heading;
        public ProgressBar Progress { get; } = progress;
        public DispatcherTimer? Timer { get; set; }
        public int? Seconds { get; set; }
        public bool Dismissed { get; set; }
    }

    private readonly StackPanel cards = new();
    private readonly Queue<Notice> pending = new();
    private Window? window;
    private bool disposed;

    public bool Enabled { get; private set; } = true;

    public void SetEnabled(bool enabled)
    {
        Enabled = enabled;
        if (!enabled)
        {
            ClearNotices();
            window?.Hide();
        }
    }

    public void Show(string text, NoticeOptions options)
    {
        if (Enabled && !disposed)
            Add(text, null, options.Color, Math.Clamp(options.Seconds, 1, 120), options.OpacityPercent, downloading: false);
    }

    public void ShowReminder(string text, Action snooze)
    {
        if (Enabled && !disposed)
            Add("Напоминание", text, NoticeColor.Blue, 25, null, downloading: false, action: snooze, actionLabel: "Отложить на 5 минут");
    }

    public Notice? ShowShutdown(string text, Action cancel) => Enabled && !disposed
        ? Add("Выключение компьютера", text, NoticeColor.Amber, 15, null, downloading: false, action: cancel, actionLabel: "Отменить")
        : null;

    public Notice? BeginDownload(string track) => Enabled && !disposed
        ? Add("Скачиваю музыку", track, NoticeColor.Neutral, null, null, downloading: true) : null;

    public void Report(Notice? notice, double value)
    {
        if (notice is null || notice.Dismissed || notice.Seconds is not null)
            return;
        notice.Progress.IsIndeterminate = false;
        notice.Progress.Value = Math.Clamp(value, 0, 100);
        notice.Heading.Text = $"Скачиваю музыку · {notice.Progress.Value:0}%";
    }

    public void Finish(Notice? notice, bool succeeded)
    {
        if (notice is null || notice.Dismissed)
            return;
        notice.Heading.Text = succeeded ? "Трек скачан" : "Не удалось скачать трек";
        notice.Progress.IsIndeterminate = false;
        notice.Progress.Visibility = Visibility.Collapsed;
        SetColor(notice.Card, succeeded ? NoticeColor.Green : NoticeColor.Red);
        notice.Seconds = succeeded ? 4 : 7;
        if (cards.Children.Contains(notice.Card))
            StartTimer(notice);
    }

    private Notice Add(string text, string? detail, NoticeColor color, int? seconds, int? opacityPercent, bool downloading,
        Action? action = null, string? actionLabel = null)
    {
        var close = new Button
        {
            Style = (Style)overlayOpacity.FindResource("NikaCloseButton"),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Hidden, ToolTip = "Закрыть уведомление"
        };
        System.Windows.Automation.AutomationProperties.SetName(close, "Закрыть уведомление");
        DockPanel.SetDock(close, Dock.Right);
        var heading = new TextBlock
        {
            Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.WhiteSmoke, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 90, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 3)
        };
        var progress = new ProgressBar
        {
            Style = (Style)overlayOpacity.FindResource("NikaNoticeProgress"),
            Height = 5, Margin = new Thickness(0, 9, 0, 1), Foreground = new SolidColorBrush(Color.FromRgb(157, 176, 206)),
            Background = new SolidColorBrush(Color.FromRgb(75, 79, 91)), IsIndeterminate = downloading,
            Visibility = downloading ? Visibility.Visible : Visibility.Collapsed
        };
        var content = new StackPanel();
        content.Children.Add(heading);
        if (detail is not null)
            content.Children.Add(new TextBlock
            {
                Text = detail, Foreground = Brushes.LightGray, TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = action is null ? TextWrapping.NoWrap : TextWrapping.Wrap,
                MaxHeight = 110, Margin = new Thickness(0, 3, 0, 0)
            });
        content.Children.Add(progress);
        var layout = new DockPanel();
        layout.Children.Add(close);
        layout.Children.Add(content);
        var card = new Border
        {
            Child = layout, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(14, 10, 10, 10),
            UseLayoutRounding = true
        };
        SetColor(card, color);
        if (opacityPercent is int opacity)
            card.Opacity = Math.Clamp(opacity, 35, 100) / 100.0;
        else
            card.SetBinding(UIElement.OpacityProperty, new Binding(nameof(Slider.Value)) { Source = overlayOpacity });
        var notice = new Notice(card, heading, progress) { Seconds = seconds };
        card.Tag = notice;
        close.Click += (_, _) => Dismiss(notice);
        if (action is not null)
        {
            var button = new Button { Content = actionLabel, Style = (Style)overlayOpacity.FindResource("NikaPopupButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0) };
            button.Click += (_, _) =>
            {
                if (notice.Dismissed)
                    return;
                Dismiss(notice);
                action();
            };
            content.Children.Add(button);
        }
        card.MouseEnter += (_, _) =>
        {
            close.Visibility = Visibility.Visible;
            notice.Timer?.Stop();
        };
        card.MouseLeave += (_, _) =>
        {
            close.Visibility = Visibility.Hidden;
            StartTimer(notice);
        };
        pending.Enqueue(notice);
        ShowPending();
        return notice;
    }

    private void ShowPending()
    {
        while (cards.Children.Count < 2 && pending.TryDequeue(out var notice))
        {
            if (notice.Dismissed)
                continue;
            cards.Children.Add(notice.Card);
            StartTimer(notice);
        }
        if (cards.Children.Count == 0)
        {
            window?.Hide();
            return;
        }
        if (window is null)
        {
            window = new Window
            {
                Content = cards, Width = 340, SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
                Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false
            };
            window.SizeChanged += (_, _) => PositionWindow();
            window.Closing += (_, e) => e.Cancel = !disposed;
        }
        PositionWindow();
        if (!window.IsVisible)
            window.Show();
    }

    private void PositionWindow()
    {
        if (window is null)
            return;
        Rect area = SystemParameters.WorkArea;
        window.Left = Math.Max(area.Left, area.Right - window.Width - 16);
        window.Top = Math.Max(area.Top, area.Bottom - window.ActualHeight - 14);
    }

    private void StartTimer(Notice notice)
    {
        if (notice.Dismissed || notice.Card.IsMouseOver || notice.Seconds is not int seconds)
            return;
        if (notice.Timer is null)
        {
            notice.Timer = new DispatcherTimer();
            notice.Timer.Tick += (_, _) => Dismiss(notice);
        }
        notice.Timer.Stop();
        notice.Timer.Interval = TimeSpan.FromSeconds(seconds);
        notice.Timer.Start();
    }

    internal void Dismiss(Notice notice)
    {
        if (notice.Dismissed)
            return;
        notice.Timer?.Stop();
        notice.Dismissed = true;
        notice.Progress.IsIndeterminate = false;
        cards.Children.Remove(notice.Card);
        ShowPending();
    }

    private static void SetColor(Border card, NoticeColor color)
    {
        var (background, outline) = color switch
        {
            NoticeColor.Green => (Color.FromRgb(40, 66, 54), Color.FromRgb(89, 131, 106)),
            NoticeColor.Blue => (Color.FromRgb(40, 55, 75), Color.FromRgb(84, 112, 153)),
            NoticeColor.Amber => (Color.FromRgb(69, 55, 38), Color.FromRgb(140, 114, 72)),
            NoticeColor.Red => (Color.FromRgb(70, 43, 48), Color.FromRgb(139, 82, 92)),
            NoticeColor.Purple => (Color.FromRgb(57, 47, 73), Color.FromRgb(111, 92, 141)),
            _ => (Color.FromRgb(42, 44, 51), Color.FromRgb(84, 88, 101))
        };
        card.Background = new SolidColorBrush(background);
        card.BorderBrush = new SolidColorBrush(outline);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ClearNotices();
        window?.Close();
    }

    private void ClearNotices()
    {
        foreach (var child in cards.Children.OfType<Border>())
        {
            if (child.Tag is Notice notice)
            {
                notice.Dismissed = true;
                notice.Timer?.Stop();
                notice.Progress.IsIndeterminate = false;
            }
        }
        foreach (var notice in pending)
            notice.Dismissed = true;
        pending.Clear();
        cards.Children.Clear();
    }
}
