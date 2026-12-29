using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NekoHelper.App;

internal sealed class AnswerWindow : Window
{
    private readonly DispatcherTimer timer = new();
    private readonly TextBox body;
    private readonly Button actionButton;
    private readonly Button copy = new() { Content = "Копировать", Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBlock status = new() { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 6), Foreground = Brushes.LightGray };
    private readonly WrapPanel actions = new();
    private readonly WrapPanel photos = new() { Margin = new Thickness(0, 8, 0, 0) };
    private Window? photoViewer;

    public bool KeepOpenOnAction { get; init; }

    public AnswerWindow(Action? openResults, string actionLabel = "Открыть результаты Google",
        string initialText = "Ищу короткий ответ…", bool compact = false)
    {
        var area = SystemParameters.WorkArea;
        Title = "Ответ Ники";
        Width = Math.Min(430, area.Width - 24);
        Height = Math.Min(compact ? 180 : 390, area.Height - 24);
        Left = area.Right - Width - 12;
        Top = area.Top + 12;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Foreground = Brushes.WhiteSmoke;
        FontFamily = new FontFamily("Segoe UI");
        Resources[typeof(Button)] = CreateButtonStyle();
        var panel = new DockPanel { Margin = new Thickness(14) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var close = new Button { Content = "×", Width = 32, ToolTip = compact || openResults is null ? "Закрыть" : "Закрыть и остановить чтение" };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        copy.Click += (_, _) => CopyAnswer();
        DockPanel.SetDock(copy, Dock.Right);
        header.Children.Add(copy);
        header.Children.Add(new TextBlock { Text = "Ника", FontSize = 18 });
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        DockPanel.SetDock(status, Dock.Top);
        panel.Children.Add(status);
        actionButton = new Button
        {
            Content = actionLabel, Margin = new Thickness(0, 10, 6, 0),
            Visibility = compact || openResults is null ? Visibility.Collapsed : Visibility.Visible
        };
        actionButton.Click += (_, _) =>
        {
            if (!KeepOpenOnAction)
                Close();
            openResults?.Invoke();
        };
        actions.Children.Add(actionButton);
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        body = new TextBox
        {
            Text = initialText, TextWrapping = TextWrapping.Wrap, FontSize = 15,
            IsReadOnly = true, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Brushes.WhiteSmoke, Padding = new Thickness(0, 3, 4, 3)
        };
        var content = new StackPanel();
        content.Children.Add(body);
        content.Children.Add(photos);
        panel.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(43, 44, 48)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(86, 88, 97)),
            CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), Child = panel
        };
        timer.Tick += (_, _) => { if (photoViewer is null && !IsMouseOver && !body.IsKeyboardFocusWithin) Close(); };
        Closed += (_, _) => timer.Stop();
    }

    public Button AddSecondaryAction(Action<Button> action)
    {
        var button = new Button { Margin = new Thickness(0, 10, 6, 0) };
        button.Click += (_, _) => action(button);
        actions.Children.Add(button);
        return button;
    }

    public void SetActionVisible(bool visible) =>
        actionButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    public void SetStatus(string text)
    {
        status.Text = text;
        status.Visibility = Visibility.Visible;
    }

    public void SetAnswer(string text, IReadOnlyList<string> images)
    {
        body.Text = text;
        photos.Children.Clear();
        foreach (string entry in images)
        {
            var parts = entry.Split('\n', 2);
            string address = parts[0];
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                using var stream = address.StartsWith("data:image/", StringComparison.Ordinal)
                    ? new MemoryStream(Convert.FromBase64String(address[(address.IndexOf(',') + 1)..])) : null;
                if (stream is not null)
                    bitmap.StreamSource = stream;
                else if (Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps)
                    bitmap.UriSource = uri;
                else
                    continue;
                bitmap.EndInit();
                AddPhoto(bitmap, parts.ElementAtOrDefault(1), 158, 99);
            }
            catch (Exception error) when (error is FormatException or IOException or NotSupportedException or InvalidOperationException)
            {
                System.Diagnostics.Debug.WriteLine(error.Message);
            }
        }
    }

    public void AddPreviewImage(BitmapSource bitmap, bool thumbnail = false)
    {
        if (body.Text.Length == 0)
            copy.Visibility = body.Visibility = Visibility.Collapsed;
        double width = Math.Max(1, (Width - 32) / (thumbnail ? 2 : 1) - 12);
        AddPhoto(bitmap, null, width, thumbnail ? 112 : 240);
    }

    private void AddPhoto(ImageSource bitmap, string? original, double width, double height)
    {
        var image = new Image
        {
            Source = bitmap, Width = width, Height = height,
            Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 4)
        };
        var open = new Button
        {
            Content = image, Padding = new Thickness(2),
            ToolTip = "Открыть фото", Cursor = Cursors.Hand
        };
        System.Windows.Automation.AutomationProperties.SetName(open, $"Открыть фото {photos.Children.Count + 1}");
        open.Click += (_, _) => ShowPhoto(bitmap, original);
        photos.Children.Add(open);
    }

    private void ShowPhoto(ImageSource source, string? original)
    {
        if (photoViewer is not null)
        {
            photoViewer.Activate();
            return;
        }
        var area = SystemParameters.WorkArea;
        var viewer = new Window
        {
            Title = "Фото Ники", Owner = this, Topmost = true, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = Brushes.Transparent,
            Width = Math.Min(930, area.Width - 28), Height = Math.Min(690, area.Height - 28),
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        photoViewer = viewer;
        viewer.Closed += (_, _) => photoViewer = null;
        viewer.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) viewer.Close(); };
        viewer.Resources[typeof(Button)] = CreateButtonStyle();
        var image = new Image { Source = source, Stretch = Stretch.Fill, IsHitTestVisible = false };
        var viewport = new Canvas { ClipToBounds = true, Background = Brushes.Transparent };
        viewport.Children.Add(image);
        var panel = new DockPanel { Margin = new Thickness(12) };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var percent = new TextBlock { Foreground = Brushes.WhiteSmoke, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        double zoom = 1;
        var offset = new Point();
        Point? dragAnchor = null;
        void PositionPhoto()
        {
            double fit = Math.Min(viewport.ActualWidth / source.Width, viewport.ActualHeight / source.Height);
            image.Width = source.Width * fit * zoom;
            image.Height = source.Height * fit * zoom;
            offset.X = LimitOffset(offset.X, viewport.ActualWidth, image.Width);
            offset.Y = LimitOffset(offset.Y, viewport.ActualHeight, image.Height);
            Canvas.SetLeft(image, offset.X);
            Canvas.SetTop(image, offset.Y);
            viewport.Cursor = dragAnchor.HasValue ? Cursors.SizeAll :
                image.Width > viewport.ActualWidth || image.Height > viewport.ActualHeight ? Cursors.Hand : Cursors.Arrow;
        }
        void UpdateZoom(double factor, Point anchor)
        {
            double next = Math.Clamp(zoom * factor, 0.25, 5);
            offset = anchor + (offset - anchor) * (next / zoom);
            zoom = next;
            PositionPhoto();
            percent.Text = $"{zoom:P0}";
        }
        Point Center() => new(viewport.ActualWidth / 2, viewport.ActualHeight / 2);
        Button AddButton(string label, Action action)
        {
            var button = new Button { Content = label, MinWidth = 36, Margin = new Thickness(4, 0, 0, 8) };
            button.Click += (_, _) => action();
            controls.Children.Add(button);
            return button;
        }
        AddButton("−", () => UpdateZoom(0.8, Center())).ToolTip = "Уменьшить";
        controls.Children.Add(percent);
        AddButton("+", () => UpdateZoom(1.25, Center())).ToolTip = "Увеличить";
        AddButton("×", viewer.Close).ToolTip = "Закрыть фото";
        viewport.SizeChanged += (_, _) => PositionPhoto();
        if (Uri.TryCreate(original, UriKind.Absolute, out var url) && url.Scheme == "https")
        {
            try
            {
                var large = new BitmapImage();
                void Upgrade()
                {
                    if (large.Width <= source.Width || photoViewer != viewer)
                        return;
                    source = large;
                    image.Source = large;
                    PositionPhoto();
                }
                large.DownloadCompleted += (_, _) => Upgrade();
                large.DownloadFailed += (_, _) => { };
                large.BeginInit();
                large.UriSource = url;
                large.EndInit();
                if (!large.IsDownloading)
                    Upgrade();
            }
            catch (Exception error) when (error is IOException or NotSupportedException or InvalidOperationException)
            {
                System.Diagnostics.Debug.WriteLine(error.Message);
            }
        }
        viewport.MouseWheel += (_, e) =>
        {
            UpdateZoom(Math.Pow(1.25, e.Delta / 120d), e.GetPosition(viewport));
            e.Handled = true;
        };
        viewport.MouseLeftButtonDown += (_, e) =>
        {
            if (image.Width <= viewport.ActualWidth && image.Height <= viewport.ActualHeight)
                return;
            if (viewport.CaptureMouse())
            {
                dragAnchor = e.GetPosition(viewport);
                PositionPhoto();
                e.Handled = true;
            }
        };
        viewport.MouseMove += (_, e) =>
        {
            if (dragAnchor is not { } previous)
                return;
            Point point = e.GetPosition(viewport);
            offset += point - previous;
            dragAnchor = point;
            PositionPhoto();
        };
        viewport.MouseLeftButtonUp += (_, _) => viewport.ReleaseMouseCapture();
        viewport.LostMouseCapture += (_, _) => { dragAnchor = null; PositionPhoto(); };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var toolbar = new DockPanel { Background = Brushes.Transparent, LastChildFill = false };
        DockPanel.SetDock(controls, Dock.Right);
        toolbar.Children.Add(controls);
        toolbar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource == toolbar && e.LeftButton == MouseButtonState.Pressed)
                viewer.DragMove();
        };
        DockPanel.SetDock(toolbar, Dock.Top);
        panel.Children.Add(toolbar);
        panel.Children.Add(viewport);
        viewer.Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(43, 44, 48)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(86, 88, 97)),
            CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), Child = panel
        };
        percent.Text = $"{zoom:P0}";
        viewer.Show();
    }

    private static double LimitOffset(double offset, double viewportSize, double imageSize) =>
        imageSize <= viewportSize ? (viewportSize - imageSize) / 2 : Math.Clamp(offset, viewportSize - imageSize, 0);

    private void CopyAnswer()
    {
        try
        {
            Clipboard.SetText(body.SelectionLength > 0 ? body.SelectedText : body.Text);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
    }

    private static Style CreateButtonStyle()
    {
        const string markup = """
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
              <Setter Property="Background" Value="#414248" />
              <Setter Property="Foreground" Value="#F4F4F5" />
              <Setter Property="Padding" Value="10,5" />
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="Button">
                    <Border x:Name="Surface" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            Background="{TemplateBinding Background}" CornerRadius="8" Padding="{TemplateBinding Padding}">
                      <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Surface" Property="Background" Value="#555761"/></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        return (Style)System.Windows.Markup.XamlReader.Parse(markup);
    }

    public bool HasCloseTimer => timer.IsEnabled;

    public void CloseAfter(TimeSpan delay)
    {
        timer.Stop();
        timer.Interval = delay;
        timer.Start();
    }
}
