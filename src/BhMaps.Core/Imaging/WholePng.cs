using System.Buffers.Binary;
using System.IO.Compression;

namespace BhMaps.Core.Imaging;

/// <summary>Tells whether a PNG is complete and undamaged. Windows does not: it draws a file that breaks off, or whose
/// data is damaged, with clear pixels for the part it could not read, and reports no error.</summary>
internal static class WholePng
{
    private const int HeaderLength = 13;

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>True only when every block up to the end mark is there with the right checksum, the first is the only
    /// header, and the picture data is exactly the rows that header names. Anything beyond them, further frames of an
    /// animation included, is never drawn here, so nobody can say it is empty.</summary>
    public static bool Check(ReadOnlySpan<byte> file)
    {
        if (!file.StartsWith(Signature))
        {
            return false;
        }

        long expected = 0;
        using var packed = new MemoryStream();
        var rest = file[Signature.Length..];
        // A block is its length (4 bytes), its name (4), its data, and a checksum over name and data (4).
        while (rest.Length >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(rest);
            if (length > rest.Length - 12)
            {
                return false;
            }

            var named = rest.Slice(4, 4 + (int)length);
            var name = named[..4];
            var data = named[4..];
            if (Crc(named) != BinaryPrimitives.ReadUInt32BigEndian(rest[(8 + (int)length)..]))
            {
                return false;
            }

            if (expected == 0)
            {
                expected = name.SequenceEqual("IHDR"u8) ? UnpackedLength(data) : 0;
                if (expected == 0)
                {
                    return false;
                }
            }
            else if (name.SequenceEqual("IHDR"u8) || name.SequenceEqual("fdAT"u8))
            {
                return false;
            }
            else if (name.SequenceEqual("IDAT"u8))
            {
                packed.Write(data);
            }
            else if (name.SequenceEqual("IEND"u8))
            {
                return UnpacksTo(packed, expected);
            }

            rest = rest[(12 + (int)length)..];
        }

        return false;
    }

    /// <summary>Packed data ends with a checksum of what it unpacks to. Comparing the last four bytes with it also
    /// shows that nothing follows the picture, which the unpacking would leave out without a word.</summary>
    private static bool UnpacksTo(MemoryStream packed, long expected)
    {
        if (packed.Length < 4)
        {
            return false;
        }

        var closing = BinaryPrimitives.ReadUInt32BigEndian(packed.GetBuffer().AsSpan((int)packed.Length - 4, 4));
        packed.Position = 0;
        var buffer = new byte[64 * 1024];
        long total = 0;
        uint a = 1;
        uint b = 0;
        try
        {
            using var unpacked = new ZLibStream(packed, CompressionMode.Decompress);
            for (var read = unpacked.Read(buffer); read > 0; read = unpacked.Read(buffer))
            {
                total += read;
                foreach (var value in buffer.AsSpan(0, read))
                {
                    a = (a + value) % 65521;
                    b = (b + a) % 65521;
                }
            }
        }
        catch (InvalidDataException)
        {
            return false;
        }

        return total == expected && ((b << 16) | a) == closing;
    }

    /// <summary>The size of all rows before packing, each with its one filter byte. 0 for a header that makes no
    /// sense.</summary>
    private static long UnpackedLength(ReadOnlySpan<byte> header)
    {
        if (header.Length != HeaderLength)
        {
            return 0;
        }

        long width = BinaryPrimitives.ReadUInt32BigEndian(header);
        long height = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        var channels = header[9] switch
        {
            0 or 3 => 1,
            2 => 3,
            4 => 2,
            6 => 4,
            _ => 0,
        };
        var bitsPerPixel = channels * header[8];
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue || bitsPerPixel == 0)
        {
            return 0;
        }

        if (header[12] == 0)
        {
            return Rows(width, height, bitsPerPixel);
        }

        // Interlaced: seven smaller pictures, each taking every so many pixels from its own starting corner.
        return Rows(Part(width, 0, 8), Part(height, 0, 8), bitsPerPixel)
            + Rows(Part(width, 4, 8), Part(height, 0, 8), bitsPerPixel)
            + Rows(Part(width, 0, 4), Part(height, 4, 8), bitsPerPixel)
            + Rows(Part(width, 2, 4), Part(height, 0, 4), bitsPerPixel)
            + Rows(Part(width, 0, 2), Part(height, 2, 4), bitsPerPixel)
            + Rows(Part(width, 1, 2), Part(height, 0, 2), bitsPerPixel)
            + Rows(width, Part(height, 1, 2), bitsPerPixel);
    }

    private static long Part(long size, int start, int step) => (size - start + step - 1) / step;

    private static long Rows(long width, long height, int bitsPerPixel) =>
        width == 0 ? 0 : height * (1 + (((width * bitsPerPixel) + 7) / 8));

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc = CrcTable[(byte)(crc ^ b)] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) == 0 ? value >> 1 : 0xEDB88320 ^ (value >> 1);
            }

            table[i] = value;
        }

        return table;
    }
}
