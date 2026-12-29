using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NekoHelper.App;

internal static class TelegramImages
{
    public static byte[] EncodePng(BitmapSource image)
    {
        using var data = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(data);
        return data.ToArray();
    }

    public static BitmapSource? ReadPng(IDataObject? data)
    {
        if (data is null)
            return null;

        // Prefer the original PNG over the bitmap synthesized by Windows.
        foreach (string format in new[] { "PNG", "image/png" })
        {
            try
            {
                if (data.TryGetData(format, false, out MemoryStream? png))
                {
                    png.Position = 0;
                    return Decode(png);
                }
                if (data.TryGetData(format, false, out byte[]? bytes))
                {
                    using var stream = new MemoryStream(bytes, writable: false);
                    return Decode(stream);
                }
            }
            catch (Exception ex) when (IsImageError(ex))
            {
                // Some applications advertise PNG but only supply a usable bitmap.
            }
        }
        return null;
    }

    public static BitmapSource? NormalizeBitmap(BitmapSource? bitmap)
    {
        if (bitmap is null || (bitmap.Format != PixelFormats.Bgra32 && bitmap.Format != PixelFormats.Pbgra32))
            return bitmap;

        // Legacy 32-bit Windows bitmaps can have an unused, all-zero alpha byte.
        // Reinterpret those bytes as BGRX without multiplying the colors by zero.
        int stride = checked(bitmap.PixelWidth * 4);
        byte[] row = new byte[stride];
        for (int y = 0; y < bitmap.PixelHeight; y++)
        {
            bitmap.CopyPixels(new Int32Rect(0, y, bitmap.PixelWidth, 1), row, stride, 0);
            for (int i = 3; i < row.Length; i += 4)
                if (row[i] != 0)
                    return bitmap;
        }
        byte[] pixels = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(pixels, stride, 0);
        var opaque = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, bitmap.DpiX, bitmap.DpiY,
            PixelFormats.Bgr32, null, pixels, stride);
        opaque.Freeze();
        return opaque;
    }

    public static bool IsPhotoFile(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff";

    public static BitmapSource? FilePreview(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Decode(stream, maxSide: 1280);
        }
        catch (Exception ex) when (IsImageError(ex) || ex is UnauthorizedAccessException)
        {
            // The original file can still be sent as a document.
            return null;
        }
    }

    private static BitmapImage Decode(Stream stream, int maxSide = 0)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (maxSide > 0)
        {
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (Math.Max(frame.PixelWidth, frame.PixelHeight) > maxSide)
            {
                if (frame.PixelWidth >= frame.PixelHeight)
                    image.DecodePixelWidth = maxSide;
                else
                    image.DecodePixelHeight = maxSide;
            }
            stream.Position = 0;
        }
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static bool IsImageError(Exception ex) => ex is IOException or FormatException or NotSupportedException
        or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException;
}
