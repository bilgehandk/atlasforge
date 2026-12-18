using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace AtlasForge.Core.Imaging;

/// <summary>
/// Zero-dependency RFC 2083 PNG encoder and decoder backed by BCL ZLibStream.
/// Decoding supports 8-bit Grayscale (0), RGB (2), Indexed Palette (3), Grayscale+Alpha (4), RGBA (6), and all 5 PNG filters.
/// </summary>
public static class PngCodec
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Encode(RgbaImage image, CompressionLevel compressionLevel = CompressionLevel.Optimal)
    {
        ArgumentNullException.ThrowIfNull(image);
        using var output = new MemoryStream(image.Width * image.Height + 128);
        output.Write(Signature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[0..4], image.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], image.Height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(output, "IHDR"u8, ihdr);

        using var compressed = new MemoryStream();
        CompressImageData(image, compressionLevel, compressed);
        WriteChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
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

    public static RgbaImage Load(string path) => Decode(File.ReadAllBytes(path));

    public static RgbaImage Decode(ReadOnlySpan<byte> pngData)
    {
        if (pngData.Length < 8 || !pngData[..8].SequenceEqual(Signature))
            throw new InvalidDataException("Invalid PNG signature.");

        int width = 0, height = 0;
        byte bitDepth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null;
        byte[]? trns = null;
        using var idat = new MemoryStream();

        int pos = 8;
        while (pos + 12 <= pngData.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(pngData.Slice(pos, 4));
            if (length < 0 || length > pngData.Length - pos - 12)
                throw new InvalidDataException("Truncated PNG chunk.");

            var type = pngData.Slice(pos + 4, 4);
            var payload = pngData.Slice(pos + 8, length);
            pos += 12 + length;

            if (type.SequenceEqual("IHDR"u8))
            {
                if (length != 13) throw new InvalidDataException("Invalid IHDR chunk.");
                width = BinaryPrimitives.ReadInt32BigEndian(payload[0..4]);
                height = BinaryPrimitives.ReadInt32BigEndian(payload[4..8]);
                bitDepth = payload[8];
                colorType = payload[9];
                interlace = payload[12];
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                palette = payload.ToArray();
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                trns = payload.ToArray();
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                idat.Write(payload);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }
        }

        if (width <= 0 || height <= 0)
            throw new InvalidDataException("Missing PNG IHDR.");
        if (bitDepth != 8 || interlace != 0)
            throw new NotSupportedException($"Only 8-bit non-interlaced PNGs are supported (got depth={bitDepth}, interlace={interlace}).");

        int bpp = colorType switch
        {
            0 => 1, // Grayscale
            2 => 3, // RGB
            3 => 1, // Indexed
            4 => 2, // Grayscale + Alpha
            6 => 4, // RGBA
            _ => throw new NotSupportedException($"Unsupported PNG color type {colorType}.")
        };

        int stride = checked(width * bpp);
        int expectedRaw = checked(height * (stride + 1));
        byte[] raw = ArrayPool<byte>.Shared.Rent(expectedRaw);
        byte[] recon = ArrayPool<byte>.Shared.Rent(checked(height * stride));

        try
        {
            idat.Position = 0;
            using (var zlib = new ZLibStream(idat, CompressionMode.Decompress))
            {
                int totalRead = 0;
                while (totalRead < expectedRaw)
                {
                    int n = zlib.Read(raw, totalRead, expectedRaw - totalRead);
                    if (n == 0) break;
                    totalRead += n;
                }
                if (totalRead < expectedRaw)
                    throw new InvalidDataException("Incomplete PNG IDAT stream.");
            }

            // Reconstruct scanlines (PNG filters 0..4)
            for (int y = 0; y < height; y++)
            {
                int srcRow = y * (stride + 1);
                byte filter = raw[srcRow];
                int dstRow = y * stride;
                int prevRow = (y - 1) * stride;

                for (int i = 0; i < stride; i++)
                {
                    byte x = raw[srcRow + 1 + i];
                    byte a = i >= bpp ? recon[dstRow + i - bpp] : (byte)0;
                    byte b = y > 0 ? recon[prevRow + i] : (byte)0;
                    byte c = (y > 0 && i >= bpp) ? recon[prevRow + i - bpp] : (byte)0;

                    recon[dstRow + i] = filter switch
                    {
                        0 => x,
                        1 => (byte)(x + a),
                        2 => (byte)(x + b),
                        3 => (byte)(x + ((a + b) >> 1)),
                        4 => (byte)(x + PaethPredictor(a, b, c)),
                        _ => throw new InvalidDataException($"Unknown PNG filter {filter}.")
                    };
                }
            }

            var img = new RgbaImage(width, height);
            for (int y = 0; y < height; y++)
            {
                int srcRow = y * stride;
                int dstRow = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int d = dstRow + x * 4;
                    switch (colorType)
                    {
                        case 6: // RGBA
                        {
                            int s = srcRow + x * 4;
                            img.Pixels[d] = recon[s];
                            img.Pixels[d + 1] = recon[s + 1];
                            img.Pixels[d + 2] = recon[s + 2];
                            img.Pixels[d + 3] = recon[s + 3];
                            break;
                        }
                        case 2: // RGB
                        {
                            int s = srcRow + x * 3;
                            img.Pixels[d] = recon[s];
                            img.Pixels[d + 1] = recon[s + 1];
                            img.Pixels[d + 2] = recon[s + 2];
                            img.Pixels[d + 3] = 255;
                            break;
                        }
                        case 4: // Grayscale + Alpha
                        {
                            int s = srcRow + x * 2;
                            byte g = recon[s];
                            img.Pixels[d] = g;
                            img.Pixels[d + 1] = g;
                            img.Pixels[d + 2] = g;
                            img.Pixels[d + 3] = recon[s + 1];
                            break;
                        }
                        case 0: // Grayscale
                        {
                            byte g = recon[srcRow + x];
                            img.Pixels[d] = g;
                            img.Pixels[d + 1] = g;
                            img.Pixels[d + 2] = g;
                            img.Pixels[d + 3] = 255;
                            break;
                        }
                        case 3: // Indexed palette
                        {
                            if (palette is null) throw new InvalidDataException("Indexed PNG missing PLTE chunk.");
                            int idx = recon[srcRow + x];
                            int p = idx * 3;
                            if (p + 2 >= palette.Length)
                                throw new InvalidDataException($"Indexed PNG palette index {idx} out of bounds.");
                            img.Pixels[d] = palette[p];
                            img.Pixels[d + 1] = palette[p + 1];
                            img.Pixels[d + 2] = palette[p + 2];
                            img.Pixels[d + 3] = (trns is not null && idx < trns.Length) ? trns[idx] : (byte)255;
                            break;
                        }
                    }
                }
            }

            return img;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
            ArrayPool<byte>.Shared.Return(recon);
        }
    }

    private static byte PaethPredictor(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static void CompressImageData(RgbaImage image, CompressionLevel level, MemoryStream destination)
    {
        using var zlib = new ZLibStream(destination, level, leaveOpen: true);
        int stride = image.Width * 4;
        byte[] scanline = ArrayPool<byte>.Shared.Rent(stride + 1);
        try
        {
            scanline[0] = 1; // PNG Sub filter
            for (int y = 0; y < image.Height; y++)
            {
                int rowOffset = y * stride;
                for (int i = 0; i < stride; i++)
                {
                    byte current = image.Pixels[rowOffset + i];
                    byte left = i >= 4 ? image.Pixels[rowOffset + i - 4] : (byte)0;
                    scanline[i + 1] = (byte)(current - left);
                }
                zlib.Write(scanline, 0, stride + 1);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scanline);
        }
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
