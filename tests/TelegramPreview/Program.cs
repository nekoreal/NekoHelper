using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoHelper.App;

// Run on Windows with dotnet run --project tests/TelegramPreview.
// The test uses an in-memory data object, never the system clipboard or Telegram.
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var bitmap = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 23, 47, 246, 0, 23, 47, 246, 0 }, 8);
        var corrected = TelegramImages.NormalizeBitmap(bitmap)!;
        var card = new AnswerWindow(null, initialText: "") { Opacity = 0, SizeToContent = SizeToContent.Height };
        try
        {
            card.AddPreviewImage(corrected);
            card.Show();
            card.UpdateLayout();
            var content = (FrameworkElement)card.Content;
            var render = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),
                (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            render.Render(content);
            var pixels = new byte[render.PixelWidth * render.PixelHeight * 4];
            render.CopyPixels(pixels, render.PixelWidth * 4, 0);
            int visible = 0;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i] < 30 && pixels[i + 1] < 55 && pixels[i + 2] > 240)
                    visible++;
            if (visible < 500)
                throw new InvalidOperationException("The legacy bitmap is invisible in the rendered card.");
        }
        finally { card.Close(); }

        var transparent = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 0, 0, 0, 0, 23, 47, 246, 124 }, 8);
        if (TelegramImages.NormalizeBitmap(transparent) != transparent)
            throw new InvalidOperationException("A valid alpha channel was discarded.");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(transparent));
        using var stream = new MemoryStream();
        png.Save(stream);
        var data = new DataObject();
        data.SetData("PNG", stream, false);
        var decoded = TelegramImages.ReadPng(data) ?? throw new InvalidOperationException("Missing PNG.");
        var result = new byte[8];
        new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0).CopyPixels(result, 8, 0);
        if (result[3] != 0 || result[7] != 124)
            throw new InvalidOperationException("The original PNG lost its transparency.");
        Console.WriteLine("Telegram preview rendering and PNG transparency passed.");
    }
}
