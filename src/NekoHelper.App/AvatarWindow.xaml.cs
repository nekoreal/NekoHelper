using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NekoHelper.App;

public partial class AvatarWindow : Window
{
    private static readonly Lazy<BitmapSource[]> SharedFrames = new(LoadFrames);
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer gestures;
    private readonly DispatcherTimer speechTimer;
    private readonly NikaVoice voice;
    private double speechOpening;
    private bool wantsBusy;
    private bool showsBusy;
    private bool listening;
    private int frame;
    private long busySince;

    internal AvatarWindow(NikaVoice voice)
    {
        this.voice = voice;
        InitializeComponent();
        AvatarPortrait.Prepare(SharedFrames.Value);
        AvatarPortrait.ShowFrame(0);
        timer = new DispatcherTimer(DispatcherPriority.Background);
        timer.Tick += (_, _) => AdvanceFrame();
        gestures = new DispatcherTimer(DispatcherPriority.Background);
        gestures.Tick += (_, _) => AnimateIdleGesture();
        IsVisibleChanged += (_, _) => ApplyPlayback();
        speechTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        speechTimer.Tick += (_, _) => AnimateSpeech();
        voice.SpeechStarted += StartSpeechAnimation;
        Closed += (_, _) =>
        {
            voice.SpeechStarted -= StartSpeechAnimation;
            StopPlayback();
        };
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
        {
            SetPose(false);
            if (value)
                AvatarPortrait.TwitchEar(false);
        }
    }

    internal void Blink() => AvatarPortrait.Blink();

    private void StartSpeechAnimation()
    {
        if (IsVisible && SystemParameters.ClientAreaAnimation)
            speechTimer.Start();
    }

    private void AnimateSpeech()
    {
        if (!voice.IsSpeaking)
        {
            speechTimer.Stop();
            speechOpening = 0;
        }
        else
        {
            double target = Math.Clamp((voice.SpeechPeak - .025) * 3.5, 0, 1);
            speechOpening += (target - speechOpening) * (target > speechOpening ? .75 : .50);
        }
        AvatarPortrait.SetSpeechOpening(speechOpening);
    }

    private void SetPose(bool busy)
    {
        showsBusy = busy;
        AssistantAvatar.Tag = busy ? "Busy" : listening ? "Listening" : "Idle";
        frame = busy ? 2 : listening ? 1 : 0;
        AvatarPortrait.ShowFrame(frame);
        ApplyPlayback();
    }

    private void ApplyPlayback()
    {
        StopPlayback();
        if (IsVisible && SystemParameters.ClientAreaAnimation)
        {
            if (voice.IsSpeaking)
                StartSpeechAnimation();
            if (showsBusy)
            {
                timer.Interval = TimeSpan.FromMilliseconds(850);
                timer.Start();
            }
            else if (!listening)
            {
                gestures.Interval = TimeSpan.FromMilliseconds(Random.Shared.Next(1700, 3300));
                gestures.Start();
            }
        }
    }

    private void StopPlayback()
    {
        timer.Stop();
        gestures.Stop();
        speechTimer.Stop();
        speechOpening = 0;
        AvatarPortrait.SetSpeechOpening(0);
        AvatarPortrait.StopMotion();
    }

    private void AnimateIdleGesture()
    {
        if (frame != 0 || showsBusy)
            return;
        if (Random.Shared.Next(4) == 0)
            AvatarPortrait.TwitchEar(Random.Shared.Next(2) == 0);
        else
            AvatarPortrait.Blink();
        gestures.Interval = TimeSpan.FromMilliseconds(Random.Shared.Next(2100, 4700));
    }

    private void AdvanceFrame()
    {
        if (showsBusy && !wantsBusy)
        {
            SetPose(false);
            return;
        }

        frame = frame == 2 ? 3 : 2;
        AvatarPortrait.ShowFrame(frame);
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
