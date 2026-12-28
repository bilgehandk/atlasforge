using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Imaging;

public enum Ktx2SupercompressionScheme : uint
{
    None = 0,
    BasisLz = 1,
    Zstandard = 2,
    Zlib = 3
}

public enum Ktx2VkFormat : uint
{
    Undefined = 0,
    R8Unorm = 9,
    R8G8B8A8Unorm = 37,
    R8G8B8A8Srgb = 43
}

public sealed record Ktx2EncodeOptions(
    AtlasColorSpace ColorSpace = AtlasColorSpace.Srgb,
    AtlasChannelMode ChannelMode = AtlasChannelMode.Rgba,
    bool PremultipliedAlpha = false,
    Ktx2SupercompressionScheme Supercompression = Ktx2SupercompressionScheme.None,
    string Writer = "AtlasForge v3.0",
    string Orientation = "rd",
    string? Swizzle = null);

public sealed record Ktx2LevelEntry(
    ulong ByteOffset,
    ulong ByteLength,
    ulong UncompressedByteLength);

public sealed record Ktx2HeaderInfo(
    Ktx2VkFormat VkFormat,
    uint TypeSize,
    uint PixelWidth,
    uint PixelHeight,
    uint PixelDepth,
    uint LayerCount,
    uint FaceCount,
    uint LevelCount,
    Ktx2SupercompressionScheme SupercompressionScheme,
    uint DfdByteOffset,
    uint DfdByteLength,
    uint KvdByteOffset,
    uint KvdByteLength,
    ulong SgdByteOffset,
    ulong SgdByteLength);

public sealed record Ktx2DecodedImage(
    Ktx2HeaderInfo Header,
    IReadOnlyList<Ktx2LevelEntry> Levels,
    IReadOnlyDictionary<string, string> KeyValueData,
    IReadOnlyList<RgbaImage> MipChain,
    bool PremultipliedAlpha);

/// <summary>
/// Zero-dependency Khronos KTX 2.0 binary texture container encoder and decoder.
/// Emits spec-compliant 80-byte headers, 24-byte level indices, DFD v1.3 Basic blocks
/// (RGBSDA, BT.709, sRGB/Linear transfer, Alpha LINEAR sample flag on sRGB, PMA flag),
/// UTF-8 lexicographically sorted KVD (KTXorientation, KTXswizzle, KTXwriter),
/// smallest-to-largest mip storage order, and optional RFC-1950 ZLIB supercompression.
/// </summary>
public static class Ktx2Codec
{
    internal static readonly byte[] MagicIdentifier =
        [0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];

    public const int HeaderSize = 80;
    public const int LevelIndexEntrySize = 24;

    internal const byte KhrDfModelRgbsda = 1;
    internal const byte KhrDfPrimariesBt709 = 1;
    internal const byte KhrDfTransferLinear = 1;
    internal const byte KhrDfTransferSrgb = 2;
    internal const byte KhrDfFlagAlphaStraight = 0;
    internal const byte KhrDfFlagAlphaPremultiplied = 1;
    internal const byte KhrDfChannelRed = 0;
    internal const byte KhrDfChannelGreen = 1;
    internal const byte KhrDfChannelBlue = 2;
    internal const byte KhrDfChannelAlpha = 15;
    internal const byte KhrDfSampleDatatypeLinear = 0x10;

    public static byte[] EncodePage(AtlasPage page, bool premultipliedAlpha, bool useZlibSupercompression = false)
    {
        ArgumentNullException.ThrowIfNull(page);

        var channelMode = page.ResolvedChannelMode == AtlasChannelMode.Auto
            ? AtlasChannelMode.Rgba
            : page.ResolvedChannelMode;
        var colorSpace = channelMode == AtlasChannelMode.LuminanceR8
            ? AtlasColorSpace.Linear
            : page.ColorSpace;
        string? swizzle = channelMode == AtlasChannelMode.LuminanceR8 ? "rrr1" : null;

        var opts = new Ktx2EncodeOptions(
            ColorSpace: colorSpace,
            ChannelMode: channelMode,
            PremultipliedAlpha: premultipliedAlpha && channelMode == AtlasChannelMode.Rgba,
            Supercompression: useZlibSupercompression ? Ktx2SupercompressionScheme.Zlib : Ktx2SupercompressionScheme.None,
            Swizzle: swizzle);

        return Encode(page.MipChain, opts);
    }

    public static void Save(string path, IReadOnlyList<RgbaImage> mipChain, Ktx2EncodeOptions? options = null)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, Encode(mipChain, options));
    }

    public static void SavePage(string path, AtlasPage page, bool premultipliedAlpha, bool useZlibSupercompression = false)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, EncodePage(page, premultipliedAlpha, useZlibSupercompression));
    }

    public static byte[] Encode(IReadOnlyList<RgbaImage> mipChain, Ktx2EncodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(mipChain);
        if (mipChain.Count == 0)
            throw new ArgumentException("Mip chain must contain at least level 0.", nameof(mipChain));

        var opts = options ?? new Ktx2EncodeOptions();
        if (opts.Supercompression is not (Ktx2SupercompressionScheme.None or Ktx2SupercompressionScheme.Zlib))
            throw new NotSupportedException($"Supercompression scheme '{opts.Supercompression}' is not supported by the built-in encoder.");

        var baseMip = mipChain[0];
        if (baseMip.Width <= 0 || baseMip.Height <= 0)
            throw new ArgumentException("Base mip dimensions must be positive.", nameof(mipChain));

        int maxAllowedLevels = (int)Math.Floor(Math.Log2(Math.Max(baseMip.Width, baseMip.Height))) + 1;
        if (mipChain.Count > maxAllowedLevels)
            throw new ArgumentException($"Mip chain count ({mipChain.Count}) exceeds maximum allowed levels ({maxAllowedLevels}) for {baseMip.Width}x{baseMip.Height}.", nameof(mipChain));

        // Verify expected halving dimensions for every mip level
        for (int level = 0; level < mipChain.Count; level++)
        {
            int expectedW = Math.Max(1, baseMip.Width >> level);
            int expectedH = Math.Max(1, baseMip.Height >> level);
            if (mipChain[level].Width != expectedW || mipChain[level].Height != expectedH)
                throw new ArgumentException($"Mip level {level} has dimensions {mipChain[level].Width}x{mipChain[level].Height}, expected {expectedW}x{expectedH}.", nameof(mipChain));
        }

        bool isSingleChannel = opts.ChannelMode == AtlasChannelMode.LuminanceR8;
        Ktx2VkFormat vkFormat = isSingleChannel
            ? Ktx2VkFormat.R8Unorm
            : (opts.ColorSpace == AtlasColorSpace.Srgb ? Ktx2VkFormat.R8G8B8A8Srgb : Ktx2VkFormat.R8G8B8A8Unorm);

        int bytesPerPixel = isSingleChannel ? 1 : 4;
        bool pmaFlag = !isSingleChannel && opts.PremultipliedAlpha;
        string? effectiveSwizzle = opts.Swizzle ?? (isSingleChannel ? "rrr1" : null);
        if (effectiveSwizzle is not null && !Ktx2Validator.IsValidSwizzle(effectiveSwizzle))
            throw new ArgumentException($"Invalid KTXswizzle value '{effectiveSwizzle}'. Must be 4 characters from [rgba01].", nameof(options));

        byte[] dfdBytes = BuildDfd(vkFormat, pmaFlag);
        byte[] kvdBytes = BuildKvd(opts.Orientation, effectiveSwizzle, opts.Writer);

        int levelCount = mipChain.Count;
        var rawPayloads = new byte[levelCount][];
        var storedPayloads = new byte[levelCount][];

        for (int level = 0; level < levelCount; level++)
        {
            rawPayloads[level] = ExtractLevelBytes(mipChain[level], isSingleChannel);
            storedPayloads[level] = opts.Supercompression == Ktx2SupercompressionScheme.Zlib
                ? CompressZlib(rawPayloads[level])
                : rawPayloads[level];
        }

        uint dfdOffset = (uint)(HeaderSize + levelCount * LevelIndexEntrySize);
        uint dfdLength = (uint)dfdBytes.Length;
        uint kvdOffset = kvdBytes.Length > 0 ? dfdOffset + dfdLength : 0u;
        uint kvdLength = (uint)kvdBytes.Length;

        // KTX 2.0 §3.11: mip level payloads are stored from smallest (levelCount - 1) to largest (0).
        // When supercompressionScheme == NONE, each level must start at a multiple of lcm(texelBlockSize, 4) = 4.
        // When supercompressionScheme == ZLIB, level images are packed contiguously with zero alignment padding.
        ulong cursor = dfdOffset + dfdLength + kvdLength;
        var levelEntries = new Ktx2LevelEntry[levelCount];
        bool alignLevels = opts.Supercompression == Ktx2SupercompressionScheme.None;

        for (int level = levelCount - 1; level >= 0; level--)
        {
            if (alignLevels)
                cursor = AlignUp(cursor, 4);

            ulong byteLen = (ulong)storedPayloads[level].Length;
            ulong uncompLen = (ulong)rawPayloads[level].Length;
            levelEntries[level] = new Ktx2LevelEntry(cursor, byteLen, uncompLen);
            cursor += byteLen;
        }

        if (cursor > int.MaxValue)
            throw new InvalidOperationException("Encoded KTX2 payload exceeds maximum array length.");

        var output = new byte[(int)cursor];
        var span = output.AsSpan();

        // 1. 12-byte identifier
        MagicIdentifier.CopyTo(span);

        // 2. 68-byte header fields
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(12, 4), (uint)vkFormat);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(16, 4), 1u); // typeSize = 1 for R8 & R8G8B8A8
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(20, 4), (uint)baseMip.Width);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(24, 4), (uint)baseMip.Height);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(28, 4), 0u); // pixelDepth
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(32, 4), 0u); // layerCount
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(36, 4), 1u); // faceCount
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(40, 4), (uint)levelCount);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(44, 4), (uint)opts.Supercompression);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(48, 4), dfdOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(52, 4), dfdLength);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(56, 4), kvdOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(60, 4), kvdLength);
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(64, 8), 0ul); // sgdByteOffset
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(72, 8), 0ul); // sgdByteLength

        // 3. Level index (level 0 .. levelCount - 1)
        for (int level = 0; level < levelCount; level++)
        {
            int idxOff = HeaderSize + level * LevelIndexEntrySize;
            BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(idxOff, 8), levelEntries[level].ByteOffset);
            BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(idxOff + 8, 8), levelEntries[level].ByteLength);
            BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(idxOff + 16, 8), levelEntries[level].UncompressedByteLength);
        }

        // 4. DFD & KVD
        dfdBytes.CopyTo(span.Slice((int)dfdOffset));
        if (kvdBytes.Length > 0)
            kvdBytes.CopyTo(span.Slice((int)kvdOffset));

        // 5. Mip payloads (smallest to largest)
        for (int level = levelCount - 1; level >= 0; level--)
        {
            storedPayloads[level].CopyTo(span.Slice((int)levelEntries[level].ByteOffset));
        }

        return output;
    }

    public static Ktx2DecodedImage Decode(ReadOnlySpan<byte> data)
    {
        var validation = Ktx2Validator.Validate(data);
        if (!validation.IsValid)
            throw new InvalidDataException($"Invalid KTX2 file: {string.Join("; ", validation.Errors)}");

        var header = ReadHeader(data);
        int levelCount = (int)Math.Max(1u, header.LevelCount);
        var levels = ReadLevelIndex(data, levelCount);
        var kvd = ReadKeyValueData(data, header.KvdByteOffset, header.KvdByteLength);

        // Read DFD flags byte (offset + 4 (totalSize) + 8 (word2) + 3 (flags))
        byte dfdFlags = data[(int)header.DfdByteOffset + 15];
        bool premultiplied = (dfdFlags & KhrDfFlagAlphaPremultiplied) != 0;

        bool isSingleChannel = header.VkFormat == Ktx2VkFormat.R8Unorm;
        var mips = new List<RgbaImage>(levelCount);

        for (int level = 0; level < levelCount; level++)
        {
            int mipW = Math.Max(1, (int)header.PixelWidth >> level);
            int mipH = Math.Max(1, (int)header.PixelHeight >> level);
            var entry = levels[level];
            var slice = data.Slice((int)entry.ByteOffset, (int)entry.ByteLength);

            byte[] raw = header.SupercompressionScheme switch
            {
                Ktx2SupercompressionScheme.None => slice.ToArray(),
                Ktx2SupercompressionScheme.Zlib => DecompressZlib(slice, (int)entry.UncompressedByteLength),
                _ => throw new NotSupportedException($"Decoding supercompression scheme '{header.SupercompressionScheme}' is not supported.")
            };

            var img = new RgbaImage(mipW, mipH);
            if (isSingleChannel)
            {
                int pxCount = mipW * mipH;
                for (int i = 0; i < pxCount; i++)
                {
                    byte y = raw[i];
                    int dst = i * 4;
                    img.Pixels[dst] = y;
                    img.Pixels[dst + 1] = y;
                    img.Pixels[dst + 2] = y;
                    img.Pixels[dst + 3] = 255;
                }
            }
            else
            {
                Buffer.BlockCopy(raw, 0, img.Pixels, 0, img.Pixels.Length);
            }

            mips.Add(img);
        }

        return new Ktx2DecodedImage(header, levels, kvd, mips, premultiplied);
    }

    public static Ktx2HeaderInfo ReadHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
            throw new InvalidDataException($"KTX2 file too small ({data.Length} bytes, minimum {HeaderSize}).");

        return new Ktx2HeaderInfo(
            VkFormat: (Ktx2VkFormat)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(12, 4)),
            TypeSize: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4)),
            PixelWidth: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(20, 4)),
            PixelHeight: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(24, 4)),
            PixelDepth: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(28, 4)),
            LayerCount: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(32, 4)),
            FaceCount: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(36, 4)),
            LevelCount: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(40, 4)),
            SupercompressionScheme: (Ktx2SupercompressionScheme)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(44, 4)),
            DfdByteOffset: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(48, 4)),
            DfdByteLength: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(52, 4)),
            KvdByteOffset: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(56, 4)),
            KvdByteLength: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(60, 4)),
            SgdByteOffset: BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(64, 8)),
            SgdByteLength: BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(72, 8)));
    }

    internal static IReadOnlyList<Ktx2LevelEntry> ReadLevelIndex(ReadOnlySpan<byte> data, int levelCount)
    {
        var list = new List<Ktx2LevelEntry>(levelCount);
        for (int i = 0; i < levelCount; i++)
        {
            int off = HeaderSize + i * LevelIndexEntrySize;
            ulong byteOff = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(off, 8));
            ulong byteLen = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(off + 8, 8));
            ulong uncompLen = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(off + 16, 8));
            list.Add(new Ktx2LevelEntry(byteOff, byteLen, uncompLen));
        }
        return list;
    }

    internal static Dictionary<string, string> ReadKeyValueData(ReadOnlySpan<byte> data, uint kvdOffset, uint kvdLength)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (kvdLength == 0)
            return result;

        int pos = (int)kvdOffset;
        int end = pos + (int)kvdLength;
        while (pos + 4 <= end)
        {
            uint entryLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
            pos += 4;
            if (entryLen == 0 || pos + entryLen > end)
                break;

            var entrySpan = data.Slice(pos, (int)entryLen);
            int nul = entrySpan.IndexOf((byte)0);
            if (nul > 0)
            {
                string key = Encoding.UTF8.GetString(entrySpan[..nul]);
                var valSpan = entrySpan[(nul + 1)..];
                if (valSpan.Length > 0 && valSpan[^1] == 0)
                    valSpan = valSpan[..^1];
                result[key] = Encoding.UTF8.GetString(valSpan);
            }

            pos += (int)entryLen;
            int pad = (4 - ((int)entryLen & 3)) & 3;
            pos += pad;
        }

        return result;
    }

    private static byte[] BuildDfd(Ktx2VkFormat format, bool premultipliedAlpha)
    {
        bool isSingleChannel = format == Ktx2VkFormat.R8Unorm;
        bool isSrgb = format == Ktx2VkFormat.R8G8B8A8Srgb;
        int channelCount = isSingleChannel ? 1 : 4;
        ushort blockSize = (ushort)(24 + channelCount * 16);
        int totalSize = 4 + blockSize;

        var buf = new byte[totalSize];
        var span = buf.AsSpan();

        // dfdTotalSize
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0, 4), (uint)totalSize);

        // Basic Descriptor Block Header (24 bytes at offset 4)
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), 0u); // vendorId=0, descriptorType=0
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(8, 4), 2u | ((uint)blockSize << 16)); // version=2

        byte transfer = isSrgb ? KhrDfTransferSrgb : KhrDfTransferLinear;
        byte flags = premultipliedAlpha ? KhrDfFlagAlphaPremultiplied : KhrDfFlagAlphaStraight;
        span[12] = KhrDfModelRgbsda;
        span[13] = KhrDfPrimariesBt709;
        span[14] = transfer;
        span[15] = flags;

        // texelBlockDimension0..3 = 0 (1x1x1x1 uncompressed texel)
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(16, 4), 0u);
        // bytesPlane0 = bytes per pixel (4 or 1), planes 1..7 = 0
        span[20] = (byte)channelCount;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(24, 4), 0u);

        ReadOnlySpan<byte> channels = isSingleChannel
            ? [KhrDfChannelRed]
            : [KhrDfChannelRed, KhrDfChannelGreen, KhrDfChannelBlue, (byte)(KhrDfChannelAlpha | (isSrgb ? KhrDfSampleDatatypeLinear : 0))];

        for (int c = 0; c < channelCount; c++)
        {
            int sOff = 28 + c * 16;
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(sOff, 2), (ushort)(c * 8)); // bitOffset
            span[sOff + 2] = 7; // bitLength = 8 - 1
            span[sOff + 3] = channels[c]; // channelType + datatype flags
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sOff + 4, 4), 0u); // samplePosition0..3
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sOff + 8, 4), 0u); // sampleLower
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sOff + 12, 4), 255u); // sampleUpper
        }

        return buf;
    }

    private static byte[] BuildKvd(string orientation, string? swizzle, string writer)
    {
        var entries = new List<(byte[] Key, byte[] Value)>();
        if (!string.IsNullOrEmpty(orientation))
            entries.Add((Encoding.UTF8.GetBytes("KTXorientation"), Encoding.UTF8.GetBytes(orientation + "\0")));
        if (!string.IsNullOrEmpty(swizzle))
            entries.Add((Encoding.UTF8.GetBytes("KTXswizzle"), Encoding.UTF8.GetBytes(swizzle + "\0")));
        if (!string.IsNullOrEmpty(writer))
            entries.Add((Encoding.UTF8.GetBytes("KTXwriter"), Encoding.UTF8.GetBytes(writer + "\0")));

        // KTX 2.0 §3.11: Key/Value entries MUST be sorted ascending by UTF-8 key bytes.
        entries.Sort((a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key.AsSpan()));

        using var ms = new MemoryStream();
        Span<byte> lenBuf = stackalloc byte[4];
        foreach (var (key, val) in entries)
        {
            int entryLen = key.Length + 1 + val.Length;
            BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)entryLen);
            ms.Write(lenBuf);
            ms.Write(key);
            ms.WriteByte(0);
            ms.Write(val);

            int pad = (4 - (entryLen & 3)) & 3;
            for (int p = 0; p < pad; p++)
                ms.WriteByte(0);
        }

        return ms.ToArray();
    }

    private static byte[] ExtractLevelBytes(RgbaImage image, bool singleChannel)
    {
        if (!singleChannel)
        {
            var copy = new byte[image.Pixels.Length];
            Buffer.BlockCopy(image.Pixels, 0, copy, 0, copy.Length);
            return copy;
        }

        int pxCount = image.Width * image.Height;
        var lum = new byte[pxCount];
        for (int i = 0; i < pxCount; i++)
        {
            int src = i * 4;
            byte r = image.Pixels[src];
            byte g = image.Pixels[src + 1];
            byte b = image.Pixels[src + 2];
            lum[i] = (r == g && g == b)
                ? r
                : (byte)Math.Clamp((int)MathF.Round(0.2126f * r + 0.7152f * g + 0.0722f * b), 0, 255);
        }
        return lum;
    }

    private static byte[] CompressZlib(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw, 0, raw.Length);
        return ms.ToArray();
    }

    private static byte[] DecompressZlib(ReadOnlySpan<byte> compressed, int expectedLength)
    {
        using var input = new MemoryStream(compressed.ToArray(), writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        var output = new byte[expectedLength];
        int totalRead = 0;
        while (totalRead < expectedLength)
        {
            int read = zlib.Read(output, totalRead, expectedLength - totalRead);
            if (read == 0)
                break;
            totalRead += read;
        }

        if (totalRead != expectedLength)
            throw new InvalidDataException($"Decompressed ZLIB mip payload truncated: got {totalRead} bytes, expected {expectedLength}.");
        return output;
    }

    private static ulong AlignUp(ulong value, ulong alignment)
    {
        ulong rem = value % alignment;
        return rem == 0 ? value : value + (alignment - rem);
    }
}
