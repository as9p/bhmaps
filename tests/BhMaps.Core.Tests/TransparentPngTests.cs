using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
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

    /// <summary>Files whose every checksum is right and that Windows draws as clear, although they hold more than it
    /// drew. The first line is the same file without any of that, which is empty.</summary>
    [Theory]
    [InlineData("nothing odd", true)]
    [InlineData("more rows than the header names", false)]
    [InlineData("a second header", false)]
    [InlineData("a first header that is too long", false)]
    [InlineData("more data after the picture's own", false)]
    [InlineData("a second frame", false)]
    public void Read_AFileThatHoldsMoreThanIsDrawn_IsNeverEmpty(string odd, bool empty)
    {
        const int height = 60;
        using var tmp = new TempDir();
        var path = tmp.Sub("odd.png");
        using (var file = File.Create(path))
        {
            file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
            var header = Header(height);
            WriteBlock(file, "IHDR", odd == "a first header that is too long" ? [.. header, 0] : header);
            if (odd is "a second header" or "a first header that is too long")
            {
                WriteBlock(file, "IHDR", header);
            }

            WriteBlock(file, "IDAT", odd == "more rows than the header names" ? Rows(height, 40) : Rows(height, 0));
            if (odd == "more data after the picture's own")
            {
                WriteBlock(file, "IDAT", Rows(0, 40));
            }
            else if (odd == "a second frame")
            {
                WriteBlock(file, "fdAT", [0, 0, 0, 1, .. Rows(0, height)]);
            }

            WriteBlock(file, "IEND", []);
        }

        Assert.Equal(empty, TransparentPng.IsFullyTransparent(path));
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

    /// <summary>A picture 64 pixels wide with four bytes per pixel.</summary>
    private static byte[] Header(int height)
    {
        var header = new byte[13];
        header[3] = 64;
        header[7] = (byte)height;
        header[8] = 8;
        header[9] = 6;
        return header;
    }

    /// <summary>Packed rows for that picture: clear ones first, then white ones. Each starts with a filter byte.</summary>
    private static byte[] Rows(int clear, int white)
    {
        const int length = 1 + (64 * 4);
        var rows = new byte[(clear + white) * length];
        rows.AsSpan(clear * length).Fill(255);
        for (var row = clear; row < clear + white; row++)
        {
            rows[row * length] = 0;
        }

        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zip.Write(rows);
        }

        return packed.ToArray();
    }

    /// <summary>Length, name, data, and the checksum of name and data, worked out bit by bit.</summary>
    private static void WriteBlock(Stream file, string name, byte[] data)
    {
        byte[] named = [.. Encoding.ASCII.GetBytes(name), .. data];
        var crc = uint.MaxValue;
        foreach (var b in named)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : 0xEDB88320 ^ (crc >> 1);
            }
        }

        var number = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(named);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        file.Write(number);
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
