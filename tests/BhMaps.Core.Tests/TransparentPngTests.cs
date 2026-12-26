using System.Windows.Media;
using System.Windows.Media.Imaging;
using BhMaps.Core.Imaging;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

public class TransparentPngTests
{
    [Fact]
    public void IsFullyTransparent_TrueForAnAllZeroAlphaPng()
    {
        using var tmp = new TempDir();
        var path = SyntheticImage.SavePng(tmp.Sub("clear.png"), 8, 8, (_, _) => (255, 0, 0, 0));

        Assert.True(TransparentPng.IsFullyTransparent(path));
    }

    [Fact]
    public void IsFullyTransparent_FalseWhenOnePixelIsOpaque()
    {
        using var tmp = new TempDir();
        var path = SyntheticImage.SavePng(tmp.Sub("almost.png"), 8, 8,
            (x, y) => (255, 0, 0, (byte)(x == 3 && y == 3 ? 1 : 0)));

        Assert.False(TransparentPng.IsFullyTransparent(path));
    }

    [Fact]
    public void IsFullyTransparent_FalseForAMissingOrUndecodableFile()
    {
        using var tmp = new TempDir();
        var junk = tmp.Sub("junk.png");
        File.WriteAllText(junk, "not an image");

        Assert.False(TransparentPng.IsFullyTransparent(junk));
        Assert.False(TransparentPng.IsFullyTransparent(Path.Combine(tmp.Path, "nope.png")));
    }

    /// <summary>The check stops at the first pixel that shows, so one far down must still be found: a wrong yes
    /// here offers a piece of the user's art for deletion.</summary>
    [Theory]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(99)]
    public void IsFullyTransparent_FalseWhenOnlyALateRowShows(int row)
    {
        using var tmp = new TempDir();
        var path = SyntheticImage.SavePng(tmp.Sub("late.png"), 5, 100,
            (x, y) => (0, 0, 0, (byte)(x == 4 && y == row ? 1 : 0)));

        Assert.False(TransparentPng.IsFullyTransparent(path));
    }

    /// <summary>Windows fills the part of a cut-off picture that is missing with clear pixels, without an error. The
    /// art here is in the lowest rows, so what is left of the file looks empty while the picture was not.</summary>
    [Theory]
    [InlineData(0.3)]
    [InlineData(0.6)]
    [InlineData(0.9)]
    public void Read_ACutOffPicture_IsNeverEmpty(double kept)
    {
        using var tmp = new TempDir();
        var path = SaveArtInTheLowestRows(tmp.Sub("cut.png"));
        Cut(path, kept);

        Assert.Null(TransparentPng.Read(path));
        Assert.False(TransparentPng.IsFullyTransparent(path));
    }

    /// <summary>A clear picture that is cut off says nothing about what was in the missing part. The last case only
    /// lacks the end mark, 12 bytes long.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(13)]
    [InlineData(12)]
    [InlineData(1)]
    public void Read_AClearPictureWithoutItsEnd_IsNotEmpty(int missing)
    {
        using var tmp = new TempDir();
        var path = SyntheticImage.SavePng(tmp.Sub("cut.png"), 300, 300, (x, y) => ((byte)(x * y), (byte)x, (byte)y, 0));
        using (var file = File.OpenWrite(path))
        {
            file.SetLength(file.Length - missing);
        }

        Assert.Null(TransparentPng.Read(path));
    }

    /// <summary>A crash while a file is written can leave its full length with zeros at the end.</summary>
    [Fact]
    public void Read_APictureWhoseRestIsZeros_IsNeverEmpty()
    {
        using var tmp = new TempDir();
        var path = SaveArtInTheLowestRows(tmp.Sub("zeros.png"));
        var bytes = File.ReadAllBytes(path);
        Array.Clear(bytes, bytes.Length * 4 / 10, bytes.Length - (bytes.Length * 4 / 10));
        File.WriteAllBytes(path, bytes);

        Assert.False(TransparentPng.IsFullyTransparent(path));
    }

    /// <summary>One wrong byte anywhere in a clear picture, header and end included, and it is no longer sure.</summary>
    [Fact]
    public void Read_AClearPictureWithAnyDamagedByte_IsNeverEmpty()
    {
        using var tmp = new TempDir();
        var path = SyntheticImage.SavePng(tmp.Sub("clear.png"), 9, 7, (x, y) => ((byte)(x * 40), (byte)(y * 30), 7, 0));
        var good = File.ReadAllBytes(path);
        Assert.True(TransparentPng.Read(path));

        for (var i = 0; i < good.Length; i++)
        {
            var bad = (byte[])good.Clone();
            bad[i] ^= 0x10;
            File.WriteAllBytes(path, bad);
            Assert.False(TransparentPng.IsFullyTransparent(path), $"byte {i} of {good.Length}");
        }
    }

    /// <summary>The kinds of whole clear pictures that must still be found, or the "changes nothing" note goes
    /// quiet: with and without interlacing, at a few sizes, and with four bytes or a palette index per pixel.</summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(5, 9)]
    [InlineData(257, 130)]
    public void Read_AWholeClearPicture_IsEmpty(int width, int height)
    {
        using var tmp = new TempDir();
        var formats = new (PixelFormat Format, BitmapPalette? Palette)[]
        {
            (PixelFormats.Bgra32, null),
            (PixelFormats.Rgba64, null),
            (PixelFormats.Indexed8, ClearPalette(200)),
            (PixelFormats.Indexed4, ClearPalette(9)),
            (PixelFormats.Indexed1, ClearPalette(2)),
        };
        foreach (var interlace in new[] { PngInterlaceOption.Off, PngInterlaceOption.On })
        {
            foreach (var (format, palette) in formats)
            {
                var stride = ((width * format.BitsPerPixel) + 7) / 8;
                var bitmap = BitmapSource.Create(width, height, 96, 96, format, palette, new byte[stride * height], stride);
                var encoder = new PngBitmapEncoder { Interlace = interlace };
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                var path = tmp.Sub("whole.png");
                using (var file = File.Create(path))
                {
                    encoder.Save(file);
                }

                Assert.True(TransparentPng.Read(path), $"{format} interlace {interlace}");
            }
        }
    }

    private static BitmapPalette ClearPalette(int colors) =>
        new(Enumerable.Range(0, colors).Select(i => Color.FromArgb(0, (byte)i, 0, 0)).ToList());

    /// <summary>Clear with colour under it, so the clear part takes room in the file, and art in the last 50 rows.</summary>
    private static string SaveArtInTheLowestRows(string path) =>
        SyntheticImage.SavePng(path, 300, 1200,
            (x, y) => ((byte)(x * y), (byte)(x + y), (byte)(x ^ y), (byte)(y >= 1150 ? 255 : 0)));

    private static void Cut(string path, double kept)
    {
        using var file = File.OpenWrite(path);
        file.SetLength((long)(file.Length * kept));
    }
}
