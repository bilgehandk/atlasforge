using System.Buffers.Binary;
using System.IO.Compression;

namespace AtlasForge.Core.Imaging;

/// <summary>
/// Zero-dependency RFC 2083 RGBA PNG encoder backed by BCL ZLibStream.
/// </summary>
public static class PngCodec
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Encode(RgbaImage image, CompressionLevel compressionLevel = CompressionLevel.Optimal)
    {
        using var output = new MemoryStream();
        output.Write(Signature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[0..4], image.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], image.Height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // color type: RGBA
        ihdr[10] = 0; // compression: deflate
        ihdr[11] = 0; // filter: adaptive
        ihdr[12] = 0; // interlace: none
        WriteChunk(output, "IHDR"u8, ihdr);

        byte[] idatPayload = CompressImageData(image, compressionLevel);
        WriteChunk(output, "IDAT"u8, idatPayload);
        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);

        return output.ToArray();
    }

    public static void Save(string path, RgbaImage image, CompressionLevel compressionLevel = CompressionLevel.Optimal)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, Encode(image, compressionLevel));
    }

    private static byte[] CompressImageData(RgbaImage image, CompressionLevel level)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, level, leaveOpen: true))
        {
            int stride = image.Width * 4;
            byte[] scanline = new byte[stride + 1];
            scanline[0] = 1; // PNG Sub filter (great compression on smooth dilated sprites)

            for (int y = 0; y < image.Height; y++)
            {
                int rowOffset = y * stride;
                for (int i = 0; i < stride; i++)
                {
                    byte current = image.Pixels[rowOffset + i];
                    byte left = i >= 4 ? image.Pixels[rowOffset + i - 4] : (byte)0;
                    scanline[i + 1] = (byte)(current - left);
                }
                zlib.Write(scanline, 0, scanline.Length);
            }
        }
        return compressed.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        output.Write(lenBytes);
        output.Write(type);
        output.Write(data);

        uint crc = ComputeCrc32(type, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in type)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (byte b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
