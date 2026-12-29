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
        Task.Run(CheckDeliveryAsync).GetAwaiter().GetResult();
    }

    private static async Task CheckDeliveryAsync()
    {
        int uploads = 0, reconnects = 0, messages = 0;
        var delivery = new TelegramDelivery(CancellationToken.None);
        Task<string?> Reconnect() { reconnects++; return Task.FromResult<string?>(null); }
        Task<TL.InputFileBase> Upload()
        {
            if (++uploads == 1)
                throw new TimeoutException();
            return Task.FromResult<TL.InputFileBase>(new TL.InputFile());
        }
        Task<TL.Message> Send(TL.InputFileBase file)
        {
            messages++;
            return Task.FromResult(new TL.Message { id = 1 });
        }
        if (await delivery.SendAttachmentAsync(Upload, Reconnect, Send) != null ||
            (uploads, reconnects, messages) != (2, 1, 1))
            throw new InvalidOperationException("An interrupted upload must recover before sending once.");

        try
        {
            await delivery.SendAttachmentAsync(Upload, Reconnect, _ =>
            {
                messages++;
                throw new TimeoutException("private data");
            });
            throw new InvalidOperationException("Expected an unconfirmed delivery.");
        }
        catch (TimeoutException ex)
        {
            string error = delivery.DescribeFailure(ex);
            if ((uploads, reconnects, messages) != (3, 1, 2) ||
                !error.Contains(TelegramDelivery.Unconfirmed) || !error.Contains("1") || error.Contains(ex.Message))
                throw new InvalidOperationException("An unconfirmed message must never be resubmitted.");
        }

        delivery = new TelegramDelivery(CancellationToken.None);
        if (await delivery.SendAsync(() => Task.FromResult<TL.Message>(null!)) != TelegramDelivery.Unconfirmed)
            throw new InvalidOperationException("An empty response cannot confirm delivery.");
        try
        {
            await delivery.SendAttachmentAsync(() => { uploads++; throw new TimeoutException(); }, Reconnect, Send);
            throw new InvalidOperationException("Expected two failed uploads.");
        }
        catch (TimeoutException ex)
        {
            if ((uploads, reconnects, messages) != (5, 2, 2) || delivery.DescribeFailure(ex).Contains(TelegramDelivery.Unconfirmed))
                throw new InvalidOperationException("The second upload failure must stop before sending.");
        }
        if (TelegramDelivery.IsConnectionFailure(new FileNotFoundException()))
            throw new InvalidOperationException("A missing file must not cause a network retry.");
        Console.WriteLine("Telegram upload recovery, partial sends and duplicate prevention passed.");
    }
}
