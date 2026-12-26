using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BhMaps.Core.Imaging;

/// <summary>Spots platform art that changes nothing in game because every pixel is clear. Safe to call from any thread.</summary>
public static class TransparentPng
{
    /// <summary>How many rows are read before the check looks at them.</summary>
    private const int RowsAtOnce = 32;

    /// <summary>True only for a complete PNG whose every pixel has alpha 0.
    /// False for anything else, including unreadable, cut-off and damaged files. The picture is decoded row by row and the answer is
    /// given at the first pixel that shows, so real art costs a few rows and only a clear picture is read whole.</summary>
    public static bool IsFullyTransparent(string path) => Read(path) ?? false;

    /// <summary>The same answer, or null for a file that could not be read to its end, for a caller that keeps it or
    /// tells the user.</summary>
    public static bool? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
            if (!IsFullyTransparent(decoder.Frames[0]))
            {
                return false;
            }

            // The part of a damaged file that Windows could not read looks clear too, and may have held the art.
            var file = new byte[stream.Length];
            stream.Position = 0;
            stream.ReadExactly(file);
            return WholePng.Check(file) ? true : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or OverflowException)
        {
            // A file we cannot read or decode is not a proven-transparent file, and removal is only ever an offer.
            return null;
        }
    }

    /// <summary>True only when every pixel of the bitmap has alpha 0.
    /// False for anything else, including a bitmap whose pixels cannot be read.</summary>
    public static bool IsFullyTransparent(BitmapSource bitmap)
    {
        try
        {
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            var width = bitmap.PixelWidth;
            var height = bitmap.PixelHeight;
            var stride = width * 4;
            var pixels = new byte[stride * Math.Min(RowsAtOnce, height)];
            for (var y = 0; y < height; y += RowsAtOnce)
            {
                var rows = Math.Min(RowsAtOnce, height - y);
                converted.CopyPixels(new Int32Rect(0, y, width, rows), pixels, stride, 0);
                for (var i = 3; i < stride * rows; i += 4)
                {
                    if (pixels[i] != 0)
                    {
                        return false;
                    }
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or OverflowException)
        {
            // A bitmap that will not convert, or is too large to buffer, is not a proven-transparent image either.
            return false;
        }
    }
}
