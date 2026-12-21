using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NekoHelper.App;

public partial class AvatarWindow : Window
{
    private readonly BitmapSource[] frames;
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer gestures;
    private int nextGesture;
    private bool wantsBusy;
    private bool showsBusy;
    private bool listening;
    private int frame;
    private long busySince;

    public AvatarWindow()
    {
        InitializeComponent();
        frames = LoadFrames();
        AvatarPortrait.Prepare(frames[0]);
        AvatarPortrait.ShowFrame(frames[0]);
        timer = new DispatcherTimer(DispatcherPriority.Background);
        timer.Tick += (_, _) => AdvanceFrame();
        gestures = new DispatcherTimer(DispatcherPriority.Background);
        gestures.Tick += (_, _) => AnimateIdleGesture();
        IsVisibleChanged += (_, _) => ApplyPlayback();
        Closed += (_, _) => StopPlayback();
        AssistantAvatar.Tag = "Idle";
        Rect desktop = SystemParameters.WorkArea;
        Left = desktop.Left + 8;
        Top = desktop.Top + 8;
    }

    public void SetBusy(bool busy)
    {
        wantsBusy = busy;
        if (busy && !showsBusy)
        {
            busySince = Environment.TickCount64;
            SetPose(true);
        }
        else if (!busy && showsBusy && (!IsVisible || !SystemParameters.ClientAreaAnimation ||
                                        Environment.TickCount64 - busySince >= 850))
            SetPose(false);
    }

    public void SetAppearance(double opacity, double size)
    {
        Opacity = opacity;
        Width = size;
        Height = size;
        AssistantAvatar.CornerRadius = new CornerRadius((size - 8) / 2);
    }

    internal void SetCaptureIndicators(bool recording, bool replay)
    {
        RecordingBadge.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        ReplayBadge.Visibility = replay ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetOutline(Color? color)
    {
        AvatarOutline.Stroke = color is { } outline ? new SolidColorBrush(outline) : null;
        AvatarOutline.Visibility = color.HasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetListening(bool value)
    {
        if (listening == value)
            return;
        listening = value;
        if (!showsBusy)
            SetPose(false);
    }

    private void SetPose(bool busy)
    {
        showsBusy = busy;
        AssistantAvatar.Tag = busy ? "Busy" : listening ? "Listening" : "Idle";
        frame = busy ? 2 : listening ? 1 : 0;
        AvatarPortrait.ShowFrame(frames[frame]);
        ApplyPlayback();
    }

    private void ApplyPlayback()
    {
        StopPlayback();
        if (IsVisible && SystemParameters.ClientAreaAnimation)
        {
            timer.Interval = TimeSpan.FromMilliseconds(showsBusy ? 850 : listening ? 850 : 5400);
            timer.Start();
            if (!showsBusy)
            {
                gestures.Interval = TimeSpan.FromMilliseconds(1300);
                gestures.Start();
            }
        }
    }

    private void StopPlayback()
    {
        timer.Stop();
        gestures.Stop();
        AvatarPortrait.StopMotion();
    }

    private void AnimateIdleGesture()
    {
        if (frame != 0 || showsBusy)
            return;
        int gesture = nextGesture++ % 4;
        if (gesture is 0 or 2)
            AvatarPortrait.Blink();
        else
            AvatarPortrait.TwitchEar(gesture == 1);
        gestures.Interval = TimeSpan.FromMilliseconds(gesture is 0 or 2 ? 1650 : 2300);
    }

    private void AdvanceFrame()
    {
        if (showsBusy && !wantsBusy)
        {
            SetPose(false);
            return;
        }

        frame = showsBusy ? (frame == 2 ? 3 : 2) : (frame == 0 ? 1 : 0);
        AvatarPortrait.ShowFrame(frames[frame]);
        timer.Interval = TimeSpan.FromMilliseconds(showsBusy ? 850 : listening ? 850 : frame == 0 ? 5400 : 950);
    }

    private static BitmapSource[] LoadFrames()
    {
        var atlas = new BitmapImage();
        atlas.BeginInit();
        atlas.UriSource = new Uri("pack://application:,,,/Assets/nika-poses.png");
        atlas.DecodePixelWidth = 192;
        atlas.CacheOption = BitmapCacheOption.OnLoad;
        atlas.EndInit();
        atlas.Freeze();

        int width = atlas.PixelWidth / 2;
        int height = atlas.PixelHeight / 2;
        var result = new BitmapSource[4];
        for (int i = 0; i < result.Length; i++)
        {
            var crop = new CroppedBitmap(atlas, new Int32Rect(i % 2 * width, i / 2 * height, width, height));
            crop.Freeze();
            result[i] = crop;
        }
        return result;
    }
}
