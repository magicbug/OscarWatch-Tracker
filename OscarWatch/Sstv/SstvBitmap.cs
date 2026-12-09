using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OscarWatch.Core.Sstv;

namespace OscarWatch.Sstv;

internal static class SstvBitmap
{
    public static WriteableBitmap Create(SstvImage image)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(image.Width, image.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
        CopyInto(bitmap, image);
        return bitmap;
    }

    public static unsafe void CopyInto(WriteableBitmap bitmap, SstvImage image)
    {
        using var buffer = bitmap.Lock();
        var span = new Span<byte>((void*)buffer.Address, buffer.RowBytes * buffer.Size.Height);
        image.CopyToBgra(span, buffer.RowBytes);
    }

    /// <summary>
    /// Decodes a saved PNG (or any image supported by Avalonia) into a 24-bit RGB <see cref="SstvImage"/>.
    /// Opens the file with read sharing and closes the stream immediately so the file is never locked.
    /// </summary>
    public static unsafe SstvImage LoadImage(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var bitmap = new Bitmap(stream);
        var width = bitmap.PixelSize.Width;
        var height = bitmap.PixelSize.Height;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        fixed (byte* ptr = pixels)
            bitmap.CopyPixels(new PixelRect(0, 0, width, height), (nint)ptr, pixels.Length, stride);

        var isRgba = bitmap.Format == PixelFormat.Rgba8888;
        var image = new SstvImage(width, height);
        var dst = image.Rgb;
        for (var y = 0; y < height; y++)
        {
            var srcRow = y * stride;
            var dstRow = y * width * 3;
            for (var x = 0; x < width; x++)
            {
                var s = srcRow + x * 4;
                var d = dstRow + x * 3;
                if (isRgba)
                {
                    dst[d] = pixels[s];
                    dst[d + 1] = pixels[s + 1];
                    dst[d + 2] = pixels[s + 2];
                }
                else
                {
                    dst[d] = pixels[s + 2];
                    dst[d + 1] = pixels[s + 1];
                    dst[d + 2] = pixels[s];
                }
            }
        }

        return image;
    }
}
