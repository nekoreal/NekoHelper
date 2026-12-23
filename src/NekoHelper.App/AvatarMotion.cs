using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace NekoHelper.App;

// The patches reshape small regions of the idle drawing, keeping their outside edges fixed.
public sealed class AvatarMotion : FrameworkElement
{
    private static readonly DependencyProperty BlinkProperty = RegisterMotion("Blink");
    private static readonly DependencyProperty EarProperty = RegisterMotion("Ear");
    private static readonly Brush MouthFill = MakeBrush(Color.FromRgb(84, 49, 50));
    private static readonly Brush MouthEdge = MakeBrush(Color.FromRgb(48, 34, 39));
    private static readonly Point[] MouthCenters = [new(.545, .634), new(.571, .623), new(.579, .604), new(.604, .584)];
    private BitmapSource? source;
    private BitmapSource[] frames = [];
    private int frameIndex;
    private double speechOpening;

    private static Brush MakeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
    private Mesh[] eyes = [];
    private Mesh? leftEar;
    private Mesh? rightEar;
    private Mesh? listeningLeftEar;
    private Mesh? listeningRightEar;
    private bool left;

    private static DependencyProperty RegisterMotion(string name) => DependencyProperty.Register(
        name, typeof(double), typeof(AvatarMotion), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public void Prepare(BitmapSource[] poses)
    {
        frames = poses;
        var idle = poses[0];
        eyes =
        [
            new Mesh(idle, new Rect(0.371, 0.428, 0.136, 0.151), [0, 1], [0, 0.26, 0.78, 1]),
            new Mesh(idle, new Rect(0.594, 0.428, 0.131, 0.151), [0, 1], [0, 0.26, 0.78, 1])
        ];
        leftEar = new Mesh(idle, new Rect(0.105, 0.068, 0.302, 0.289), [0, 0.34, 0.70, 1], [0, 0.26, 0.60, 1]);
        rightEar = new Mesh(idle, new Rect(0.606, 0.035, 0.270, 0.305), [0, 0.32, 0.68, 1], [0, 0.27, 0.61, 1]);
        listeningLeftEar = new Mesh(poses[1], new Rect(.145, .09, .29, .26), [0, .34, .70, 1], [0, .26, .60, 1]);
        listeningRightEar = new Mesh(poses[1], new Rect(.60, .03, .27, .30), [0, .32, .68, 1], [0, .27, .61, 1]);
    }

    public void ShowFrame(int index)
    {
        StopMotion();
        frameIndex = index;
        source = frames[index];
        InvalidateVisual();
    }

    public void SetSpeechOpening(double opening)
    {
        if (Math.Abs(opening - speechOpening) < .02 && (opening != 0 || speechOpening == 0))
            return;
        speechOpening = opening;
        InvalidateVisual();
    }

    public void Blink() => Pulse(BlinkProperty, 80, 34, 105);

    public void TwitchEar(bool leftEar)
    {
        left = leftEar;
        Pulse(EarProperty, 100, 15, 180);
    }

    public void StopMotion()
    {
        BeginAnimation(BlinkProperty, null);
        BeginAnimation(EarProperty, null);
    }

    private void Pulse(DependencyProperty property, int rise, int hold, int fall)
    {
        if (source is null || !IsVisible || !SystemParameters.ClientAreaAnimation)
            return;
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(rise)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(rise + hold))));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(rise + hold + fall)),
            new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        Timeline.SetDesiredFrameRate(animation, 30);
        BeginAnimation(property, animation);
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        if (source is null || RenderSize.Width <= 0 || RenderSize.Height <= 0)
            return;

        var size = RenderSize;
        var center = new Point(size.Width / 2, size.Height / 2);
        context.PushClip(new EllipseGeometry(center, center.X, center.Y));
        context.DrawImage(source, new Rect(size));
        double blink = (double)GetValue(BlinkProperty);
        if (blink > 0 && frameIndex == 0)
        {
            foreach (Mesh eye in eyes)
                eye.DrawVertical(context, size, blink);
        }
        double twitch = (double)GetValue(EarProperty);
        if (twitch > 0 && frameIndex is 0 or 1)
        {
            var ear = frameIndex == 1
                ? (left ? listeningLeftEar : listeningRightEar)
                : (left ? leftEar : rightEar);
            ear?.DrawHorizontal(context, size, twitch * (left ? -1 : 1));
        }
        if (speechOpening > .07)
        {
            var mouth = MouthCenters[frameIndex];
            var position = new Point(mouth.X * size.Width, mouth.Y * size.Height);
            double radiusX = size.Width * (.011 + .008 * speechOpening);
            double radiusY = size.Height * (.004 + .014 * speechOpening);
            context.DrawEllipse(MouthEdge, null, position, radiusX, radiusY);
            context.DrawEllipse(MouthFill, null, position, radiusX * .70, radiusY * .64);
        }
        context.Pop();
    }

    private sealed class Mesh
    {
        private readonly Rect area;
        private readonly double[] columns;
        private readonly double[] rows;
        private readonly CroppedBitmap[,] tiles;

        public Mesh(BitmapSource source, Rect region, double[] columns, double[] rows)
        {
            this.columns = columns;
            this.rows = rows;
            int x = (int)(region.X * source.PixelWidth), y = (int)(region.Y * source.PixelHeight);
            int width = (int)(region.Width * source.PixelWidth), height = (int)(region.Height * source.PixelHeight);
            area = new Rect((double)x / source.PixelWidth, (double)y / source.PixelHeight,
                (double)width / source.PixelWidth, (double)height / source.PixelHeight);
            tiles = new CroppedBitmap[rows.Length - 1, columns.Length - 1];
            for (int row = 0; row < tiles.GetLength(0); row++)
            for (int col = 0; col < tiles.GetLength(1); col++)
            {
                int x1 = x + (int)(columns[col] * width), x2 = x + (int)(columns[col + 1] * width);
                int y1 = y + (int)(rows[row] * height), y2 = y + (int)(rows[row + 1] * height);
                var tile = new CroppedBitmap(source, new Int32Rect(x1, y1, x2 - x1, y2 - y1));
                tile.Freeze();
                tiles[row, col] = tile;
            }
        }

        public void DrawVertical(DrawingContext context, Size size, double amount)
        {
            double y = area.Y * size.Height, height = area.Height * size.Height;
            double top = rows[1] + (0.47 - rows[1]) * amount;
            double bottom = rows[2] + (0.54 - rows[2]) * amount;
            DrawRow(0, 0, top);
            DrawRow(1, top, bottom);
            DrawRow(2, bottom, 1);

            void DrawRow(int row, double start, double end) => context.DrawImage(tiles[row, 0],
                new Rect(area.X * size.Width, y + start * height, area.Width * size.Width, (end - start) * height));
        }

        public void DrawHorizontal(DrawingContext context, Size size, double amount)
        {
            double x = area.X * size.Width, width = area.Width * size.Width;
            double y = area.Y * size.Height, height = area.Height * size.Height;
            for (int row = 0; row < tiles.GetLength(0); row++)
            {
                double shift = amount * (row == 1 ? 0.10 : 0.045);
                for (int col = 0; col < tiles.GetLength(1); col++)
                {
                    double start = columns[col] + (col == 0 ? 0 : shift);
                    double end = columns[col + 1] + (col == tiles.GetLength(1) - 1 ? 0 : shift);
                    context.DrawImage(tiles[row, col], new Rect(x + start * width, y + rows[row] * height,
                        (end - start) * width, (rows[row + 1] - rows[row]) * height));
                }
            }
        }
    }
}
