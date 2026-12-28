using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AtlasForge.Core.Imaging;

public enum ExrPixelType
{
    UInt = 0,
    Half = 1,
    Float = 2
}

public enum ExrCompression : byte
{
    None = 0,
    Rle = 1,
    Zips = 2,
    Zip = 3
}

public sealed record ExrChannelSpec(string Name, ExrPixelType PixelType, bool IsLinear = false, int XSampling = 1, int YSampling = 1);

public sealed record ExrLoadResult(
    RgbaImage Image,
    bool IsGreyscale,
    IReadOnlyList<string> ChannelNames,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Zero-dependency OpenEXR v2 reader (scanline &amp; tiled; NONE / ZIPS / ZIP; HALF / FLOAT / UINT)
/// with strict channel validation matching Khronos KTX-Software#1345 semantics:
/// accepts R/G/B[/A] subsets (warning on ignored extra AOV channels), preserves single-channel 'Y'
/// luminance as greyscale, and explicitly rejects unrecognized-only, Y/RY/BY, and Y/A files
/// instead of silently returning black textures.
/// </summary>
public static class ExrCodec
{
    private const uint ExrMagic = 0x01312F76u;
    private const uint FlagTiled = 0x200u;
    private const uint FlagDeep = 0x800u;
    private const uint FlagMultiPart = 0x1000u;

    public static ExrLoadResult Load(string path, bool decodeAsLinear = false, float exposureStops = 0f) =>
        Decode(File.ReadAllBytes(path), decodeAsLinear, exposureStops);

    public static ExrLoadResult Decode(ReadOnlySpan<byte> data, bool decodeAsLinear = false, float exposureStops = 0f)
    {
        if (data.Length < 16)
            throw new InvalidDataException("OpenEXR buffer is truncated.");

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4));
        if (magic != ExrMagic)
            throw new InvalidDataException($"Invalid OpenEXR magic 0x{magic:X8}.");

        uint versionField = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        uint version = versionField & 0xFFu;
        if (version != 2)
            throw new InvalidDataException($"Unsupported OpenEXR version {version}.");
        if ((versionField & FlagDeep) != 0)
            throw new NotSupportedException("OpenEXR deep scanline/tiled images are not supported.");
        if ((versionField & FlagMultiPart) != 0)
            throw new NotSupportedException("OpenEXR multi-part images are not supported.");

        bool isTiled = (versionField & FlagTiled) != 0;

        int pos = 8;
        List<ExrChannelSpec>? channels = null;
        ExrCompression compression = ExrCompression.None;
        int xMin = 0, yMin = 0, xMax = -1, yMax = -1;
        bool hasDataWindow = false;
        int tileWidth = 0, tileHeight = 0;

        while (pos < data.Length)
        {
            if (data[pos] == 0)
            {
                pos++;
                break;
            }

            string attrName = ReadNullTerminatedAscii(data, ref pos);
            string attrType = ReadNullTerminatedAscii(data, ref pos);
            if (pos + 4 > data.Length)
                throw new InvalidDataException($"Truncated OpenEXR attribute '{attrName}'.");

            int attrSize = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos, 4));
            pos += 4;
            if (attrSize < 0 || pos + attrSize > data.Length)
                throw new InvalidDataException($"Invalid OpenEXR attribute '{attrName}' size ({attrSize}).");

            var attrData = data.Slice(pos, attrSize);
            pos += attrSize;

            switch (attrName)
            {
                case "channels" when attrType == "chlist":
                    channels = ParseChannelList(attrData);
                    break;
                case "compression" when attrSize >= 1:
                    compression = (ExrCompression)attrData[0];
                    break;
                case "dataWindow" when attrSize >= 16:
                    xMin = BinaryPrimitives.ReadInt32LittleEndian(attrData.Slice(0, 4));
                    yMin = BinaryPrimitives.ReadInt32LittleEndian(attrData.Slice(4, 4));
                    xMax = BinaryPrimitives.ReadInt32LittleEndian(attrData.Slice(8, 4));
                    yMax = BinaryPrimitives.ReadInt32LittleEndian(attrData.Slice(12, 4));
                    hasDataWindow = true;
                    break;
                case "tiles" when attrSize >= 9:
                    tileWidth = BinaryPrimitives.ReadInt32LittleEndian(attrData.Slice(0, 4));
                    tileHeight = BinaryPrimitives.ReadInt32LittleEndian(attrData.Slice(4, 4));
                    break;
            }
        }

        if (channels is null || channels.Count == 0)
            throw new InvalidDataException("OpenEXR header is missing 'channels' attribute.");
        if (!hasDataWindow)
            throw new InvalidDataException("OpenEXR header is missing 'dataWindow' attribute.");

        int width = xMax - xMin + 1;
        int height = yMax - yMin + 1;
        if (width <= 0 || height <= 0)
            throw new InvalidDataException($"Invalid OpenEXR dataWindow ({width}x{height}).");

        if (compression is not (ExrCompression.None or ExrCompression.Zips or ExrCompression.Zip))
            throw new NotSupportedException($"OpenEXR compression '{compression}' is not supported (supported: NONE, ZIPS, ZIP).");

        // Strict channel validation (KTX-Software#1345 / #971 semantics)
        var channelSelection = ValidateAndSelectChannels(channels, out var warnings);

        foreach (var ch in channels)
        {
            if (ch.XSampling != 1 || ch.YSampling != 1)
                throw new NotSupportedException($"Subsampled OpenEXR channel '{ch.Name}' ({ch.XSampling}x{ch.YSampling}) is not supported.");
        }

        // OpenEXR stores channel buffers in ascending ASCII channel-name order inside each scanline/tile
        var sortedChannels = channels.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        var linearRgba = new float[width * height * 4];

        // Default RGB=0, A=1 for missing channels in partial RGB subsets
        for (int i = 3; i < linearRgba.Length; i += 4)
            linearRgba[i] = 1f;

        if (isTiled)
        {
            if (tileWidth <= 0 || tileHeight <= 0)
                throw new InvalidDataException("Tiled OpenEXR is missing valid 'tiles' descriptor.");
            DecodeTiled(data, pos, width, height, tileWidth, tileHeight, compression, sortedChannels, channelSelection, linearRgba);
        }
        else
        {
            DecodeScanlines(data, pos, width, height, yMin, compression, sortedChannels, channelSelection, linearRgba);
        }

        // Single-channel Y luminance is data (masks/SDF/height) destined for R8_UNORM: never sRGB-encode it.
        bool linearOutput = decodeAsLinear || channelSelection.IsGreyscale;
        var image = ConvertLinearToRgbaImage(linearRgba, width, height, linearOutput, exposureStops);
        return new ExrLoadResult(
            image,
            channelSelection.IsGreyscale,
            sortedChannels.Select(c => c.Name).ToArray(),
            warnings);
    }

    /// <summary>
    /// Encodes a spec-compliant single-part scanline OpenEXR v2 file from named float channel planes
    /// (supports NONE, ZIPS, and ZIP compression with HALF or FLOAT pixel types).
    /// </summary>
    public static byte[] EncodeScanline(
        int width,
        int height,
        IReadOnlyDictionary<string, float[]> channelPlanes,
        ExrPixelType pixelType = ExrPixelType.Half,
        ExrCompression compression = ExrCompression.None)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Dimensions must be positive.");
        if (channelPlanes.Count == 0)
            throw new ArgumentException("At least one channel plane is required.", nameof(channelPlanes));
        if (compression is not (ExrCompression.None or ExrCompression.Zips or ExrCompression.Zip))
            throw new NotSupportedException($"Encoding compression '{compression}' is not supported.");
        if (pixelType == ExrPixelType.UInt)
            throw new NotSupportedException("Use Half or Float for EncodeScanline.");

        var sortedNames = channelPlanes.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList();
        foreach (var name in sortedNames)
        {
            if (channelPlanes[name].Length != width * height)
                throw new ArgumentException($"Channel '{name}' length must equal width * height ({width * height}).", nameof(channelPlanes));
        }

        using var ms = new MemoryStream();
        WriteUInt32(ms, ExrMagic);
        WriteUInt32(ms, 2u); // version 2, scanline

        // channels attribute
        using (var chBuf = new MemoryStream())
        {
            foreach (var name in sortedNames)
            {
                WriteNullTerminatedAscii(chBuf, name);
                WriteInt32(chBuf, (int)pixelType);
                chBuf.WriteByte(0); // pLinear
                chBuf.WriteByte(0); chBuf.WriteByte(0); chBuf.WriteByte(0); // reserved
                WriteInt32(chBuf, 1); // xSampling
                WriteInt32(chBuf, 1); // ySampling
            }
            chBuf.WriteByte(0); // terminator
            WriteAttribute(ms, "channels", "chlist", chBuf.ToArray());
        }

        WriteAttribute(ms, "compression", "compression", [(byte)compression]);

        var box = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(box.AsSpan(0, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(box.AsSpan(4, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(box.AsSpan(8, 4), width - 1);
        BinaryPrimitives.WriteInt32LittleEndian(box.AsSpan(12, 4), height - 1);
        WriteAttribute(ms, "dataWindow", "box2i", box);
        WriteAttribute(ms, "displayWindow", "box2i", box);
        WriteAttribute(ms, "lineOrder", "lineOrder", [0]); // INCREASING_Y

        var pixelAspect = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(pixelAspect, 1.0f);
        WriteAttribute(ms, "pixelAspectRatio", "float", pixelAspect);
        WriteAttribute(ms, "screenWindowCenter", "v2f", new byte[8]);
        WriteAttribute(ms, "screenWindowWidth", "float", pixelAspect);

        ms.WriteByte(0); // end of header

        int linesPerChunk = compression == ExrCompression.Zip ? 16 : 1;
        int chunkCount = (height + linesPerChunk - 1) / linesPerChunk;
        int bytesPerSample = pixelType == ExrPixelType.Half ? 2 : 4;

        long offsetTablePos = ms.Position;
        ms.Write(new byte[chunkCount * 8]); // placeholder offset table

        var offsets = new ulong[chunkCount];
        for (int c = 0; c < chunkCount; c++)
        {
            offsets[c] = (ulong)ms.Position;
            int y0 = c * linesPerChunk;
            int lines = Math.Min(linesPerChunk, height - y0);
            var rawChunk = new byte[lines * width * sortedNames.Count * bytesPerSample];
            int dst = 0;

            for (int dy = 0; dy < lines; dy++)
            {
                int rowStart = (y0 + dy) * width;
                foreach (var name in sortedNames)
                {
                    var plane = channelPlanes[name];
                    for (int x = 0; x < width; x++)
                    {
                        float val = plane[rowStart + x];
                        if (pixelType == ExrPixelType.Half)
                        {
                            BinaryPrimitives.WriteHalfLittleEndian(rawChunk.AsSpan(dst, 2), (Half)val);
                            dst += 2;
                        }
                        else
                        {
                            BinaryPrimitives.WriteSingleLittleEndian(rawChunk.AsSpan(dst, 4), val);
                            dst += 4;
                        }
                    }
                }
            }

            byte[] payload = compression == ExrCompression.None
                ? rawChunk
                : CompressExrZipChunk(rawChunk);

            WriteInt32(ms, y0);
            WriteInt32(ms, payload.Length);
            ms.Write(payload);
        }

        // Back-patch chunk offset table
        ms.Position = offsetTablePos;
        Span<byte> offBuf = stackalloc byte[8];
        for (int c = 0; c < chunkCount; c++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(offBuf, offsets[c]);
            ms.Write(offBuf);
        }

        return ms.ToArray();
    }

    private sealed record ChannelSelection(bool IsGreyscale, HashSet<string> ActiveChannels);

    private static ChannelSelection ValidateAndSelectChannels(List<ExrChannelSpec> channels, out List<string> warnings)
    {
        warnings = [];
        bool hasR = false, hasG = false, hasB = false, hasA = false;
        bool hasY = false, hasChroma = false;

        foreach (var ch in channels)
        {
            switch (ch.Name)
            {
                case "R": hasR = true; break;
                case "G": hasG = true; break;
                case "B": hasB = true; break;
                case "A": hasA = true; break;
                case "Y": hasY = true; break;
                case "RY":
                case "BY": hasChroma = true; break;
            }
        }

        bool hasRgb = hasR || hasG || hasB;

        if (hasRgb)
        {
            var active = new HashSet<string>(StringComparer.Ordinal) { "R", "G", "B", "A" };
            foreach (var ch in channels)
            {
                if (!active.Contains(ch.Name))
                    warnings.Add($"Ignoring unsupported OpenEXR channel '{ch.Name}'.");
            }
            return new ChannelSelection(IsGreyscale: false, ActiveChannels: active);
        }

        if (hasY && hasChroma)
            throw new InvalidDataException("OpenEXR luminance/chroma (Y/RY/BY) images without RGB channels are not supported.");

        if (hasY && hasA)
            throw new InvalidDataException("OpenEXR luminance-alpha (Y/A) images without RGB channels are not supported.");

        if (hasY && channels.Count == 1)
            return new ChannelSelection(IsGreyscale: true, ActiveChannels: new HashSet<string>(StringComparer.Ordinal) { "Y" });

        if (hasY && channels.Count > 1)
        {
            var otherNames = string.Join(", ", channels.Where(c => c.Name != "Y").Select(c => c.Name));
            throw new InvalidDataException($"OpenEXR image contains 'Y' with unsupported non-color channels ({otherNames}).");
        }

        string allNames = string.Join(", ", channels.Select(c => c.Name));
        throw new InvalidDataException($"OpenEXR image has no recognized color channels (found: {allNames}). Expected R/G/B[/A] or single-channel Y.");
    }

    private static void DecodeScanlines(
        ReadOnlySpan<byte> data,
        int offsetTablePos,
        int width,
        int height,
        int yMin,
        ExrCompression compression,
        List<ExrChannelSpec> sortedChannels,
        ChannelSelection selection,
        float[] linearRgba)
    {
        int linesPerChunk = compression == ExrCompression.Zip ? 16 : 1;
        int chunkCount = (height + linesPerChunk - 1) / linesPerChunk;
        if (offsetTablePos + chunkCount * 8 > data.Length)
            throw new InvalidDataException("OpenEXR scanline offset table is truncated.");

        int bytesPerLine = width * sortedChannels.Sum(c => BytesPerSample(c.PixelType));

        for (int c = 0; c < chunkCount; c++)
        {
            ulong chunkOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offsetTablePos + c * 8, 8));
            if (chunkOffset + 8 > (ulong)data.Length)
                throw new InvalidDataException($"OpenEXR scanline chunk {c} offset out of range.");

            int p = (int)chunkOffset;
            int chunkY = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p, 4));
            int packedSize = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p + 4, 4));
            p += 8;
            if (packedSize < 0 || p + packedSize > data.Length)
                throw new InvalidDataException($"OpenEXR scanline chunk {c} payload truncated.");

            int startRow = chunkY - yMin;
            int linesInChunk = Math.Min(linesPerChunk, height - startRow);
            if (startRow < 0 || linesInChunk <= 0)
                continue;

            int expectedUncomp = linesInChunk * bytesPerLine;
            var chunkData = data.Slice(p, packedSize);
            byte[] raw = (compression == ExrCompression.None || packedSize == expectedUncomp)
                ? chunkData.ToArray()
                : DecompressExrZipChunk(chunkData, expectedUncomp);

            UnpackBlockPixels(raw, 0, startRow, width, linesInChunk, width, sortedChannels, selection, linearRgba);
        }
    }

    private static void DecodeTiled(
        ReadOnlySpan<byte> data,
        int offsetTablePos,
        int width,
        int height,
        int tileWidth,
        int tileHeight,
        ExrCompression compression,
        List<ExrChannelSpec> sortedChannels,
        ChannelSelection selection,
        float[] linearRgba)
    {
        int tilesX = (width + tileWidth - 1) / tileWidth;
        int tilesY = (height + tileHeight - 1) / tileHeight;
        int tileCount = tilesX * tilesY;
        if (offsetTablePos + tileCount * 8 > data.Length)
            throw new InvalidDataException("OpenEXR tile offset table is truncated.");

        int bytesPerPixelAllChannels = sortedChannels.Sum(c => BytesPerSample(c.PixelType));

        for (int t = 0; t < tileCount; t++)
        {
            ulong chunkOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offsetTablePos + t * 8, 8));
            if (chunkOffset + 20 > (ulong)data.Length)
                throw new InvalidDataException($"OpenEXR tile chunk {t} offset out of range.");

            int p = (int)chunkOffset;
            int dx = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p, 4));
            int dy = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p + 4, 4));
            int lx = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p + 8, 4));
            int ly = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p + 12, 4));
            int packedSize = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p + 16, 4));
            p += 20;

            if (lx != 0 || ly != 0)
                continue;
            if (packedSize < 0 || p + packedSize > data.Length)
                throw new InvalidDataException($"OpenEXR tile ({dx},{dy}) payload truncated.");

            int startX = dx * tileWidth;
            int startY = dy * tileHeight;
            int actualW = Math.Min(tileWidth, width - startX);
            int actualH = Math.Min(tileHeight, height - startY);
            if (actualW <= 0 || actualH <= 0)
                continue;

            int expectedUncomp = actualW * actualH * bytesPerPixelAllChannels;
            var chunkData = data.Slice(p, packedSize);
            byte[] raw = (compression == ExrCompression.None || packedSize == expectedUncomp)
                ? chunkData.ToArray()
                : DecompressExrZipChunk(chunkData, expectedUncomp);

            UnpackBlockPixels(raw, startX, startY, actualW, actualH, width, sortedChannels, selection, linearRgba);
        }
    }

    private static void UnpackBlockPixels(
        byte[] raw,
        int startX,
        int startY,
        int blockW,
        int blockH,
        int fullWidth,
        List<ExrChannelSpec> sortedChannels,
        ChannelSelection selection,
        float[] linearRgba)
    {
        int srcPos = 0;
        var span = raw.AsSpan();

        for (int dy = 0; dy < blockH; dy++)
        {
            int dstRow = (startY + dy) * fullWidth + startX;
            foreach (var ch in sortedChannels)
            {
                int sampleBytes = BytesPerSample(ch.PixelType);
                int planeBytes = blockW * sampleBytes;
                if (srcPos + planeBytes > raw.Length)
                    throw new InvalidDataException("OpenEXR pixel chunk is truncated.");

                if (!selection.ActiveChannels.Contains(ch.Name))
                {
                    srcPos += planeBytes;
                    continue;
                }

                for (int dx = 0; dx < blockW; dx++)
                {
                    float v = ReadSample(span.Slice(srcPos + dx * sampleBytes, sampleBytes), ch.PixelType);
                    if (!float.IsFinite(v)) v = 0f;

                    int dstIdx = (dstRow + dx) * 4;
                    if (selection.IsGreyscale)
                    {
                        linearRgba[dstIdx] = v;
                        linearRgba[dstIdx + 1] = v;
                        linearRgba[dstIdx + 2] = v;
                        linearRgba[dstIdx + 3] = 1f;
                    }
                    else
                    {
                        switch (ch.Name)
                        {
                            case "R": linearRgba[dstIdx] = v; break;
                            case "G": linearRgba[dstIdx + 1] = v; break;
                            case "B": linearRgba[dstIdx + 2] = v; break;
                            case "A": linearRgba[dstIdx + 3] = v; break;
                        }
                    }
                }

                srcPos += planeBytes;
            }
        }
    }

    private static RgbaImage ConvertLinearToRgbaImage(float[] linearRgba, int width, int height, bool decodeAsLinear, float exposureStops)
    {
        var img = new RgbaImage(width, height);
        float scale = exposureStops == 0f ? 1f : MathF.Pow(2f, exposureStops);
        int count = width * height;

        for (int i = 0; i < count; i++)
        {
            int idx = i * 4;
            float r = Math.Clamp(linearRgba[idx] * scale, 0f, 1f);
            float g = Math.Clamp(linearRgba[idx + 1] * scale, 0f, 1f);
            float b = Math.Clamp(linearRgba[idx + 2] * scale, 0f, 1f);
            float a = Math.Clamp(linearRgba[idx + 3], 0f, 1f);

            if (decodeAsLinear)
            {
                img.Pixels[idx] = ToByte(r);
                img.Pixels[idx + 1] = ToByte(g);
                img.Pixels[idx + 2] = ToByte(b);
            }
            else
            {
                img.Pixels[idx] = RgbaImage.LinearToSrgb(r);
                img.Pixels[idx + 1] = RgbaImage.LinearToSrgb(g);
                img.Pixels[idx + 2] = RgbaImage.LinearToSrgb(b);
            }

            img.Pixels[idx + 3] = ToByte(a);
        }

        return img;
    }

    private static byte[] CompressExrZipChunk(byte[] raw)
    {
        // 1. Interleave bytes (even indices in first half, odd indices in second half)
        int len = raw.Length;
        var temp = new byte[len];
        int half = (len + 1) / 2;
        int evenIdx = 0, oddIdx = half;
        for (int i = 0; i < len; i++)
        {
            if ((i & 1) == 0) temp[evenIdx++] = raw[i];
            else temp[oddIdx++] = raw[i];
        }

        // 2. Forward horizontal delta predictor
        for (int i = len - 1; i >= 1; i--)
        {
            int d = temp[i] - temp[i - 1] + 128;
            temp[i] = (byte)(d & 0xFF);
        }

        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(temp, 0, temp.Length);

        var compressed = ms.ToArray();
        // OpenEXR spec: store uncompressed if zlib did not reduce size
        return compressed.Length < raw.Length ? compressed : raw;
    }

    private static byte[] DecompressExrZipChunk(ReadOnlySpan<byte> compressed, int expectedLength)
    {
        using var input = new MemoryStream(compressed.ToArray(), writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        var temp = new byte[expectedLength];
        int total = 0;
        while (total < expectedLength)
        {
            int read = zlib.Read(temp, total, expectedLength - total);
            if (read == 0) break;
            total += read;
        }
        if (total != expectedLength)
            throw new InvalidDataException($"OpenEXR ZIP chunk truncated ({total} of {expectedLength} bytes).");

        // 1. Inverse predictor
        for (int i = 1; i < expectedLength; i++)
            temp[i] = (byte)((temp[i - 1] + temp[i] - 128) & 0xFF);

        // 2. Deinterleave bytes
        var raw = new byte[expectedLength];
        int half = (expectedLength + 1) / 2;
        int evenIdx = 0, oddIdx = half;
        for (int i = 0; i < expectedLength; i++)
            raw[i] = (i & 1) == 0 ? temp[evenIdx++] : temp[oddIdx++];

        return raw;
    }

    private static List<ExrChannelSpec> ParseChannelList(ReadOnlySpan<byte> chData)
    {
        var list = new List<ExrChannelSpec>();
        int pos = 0;
        while (pos < chData.Length && chData[pos] != 0)
        {
            string name = ReadNullTerminatedAscii(chData, ref pos);
            if (pos + 16 > chData.Length)
                throw new InvalidDataException($"Truncated OpenEXR channel descriptor for '{name}'.");

            var pixelType = (ExrPixelType)BinaryPrimitives.ReadInt32LittleEndian(chData.Slice(pos, 4));
            bool isLinear = chData[pos + 4] != 0;
            int xSampling = BinaryPrimitives.ReadInt32LittleEndian(chData.Slice(pos + 8, 4));
            int ySampling = BinaryPrimitives.ReadInt32LittleEndian(chData.Slice(pos + 12, 4));
            pos += 16;

            list.Add(new ExrChannelSpec(name, pixelType, isLinear, xSampling, ySampling));
        }
        return list;
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> data, ref int pos)
    {
        int start = pos;
        while (pos < data.Length && data[pos] != 0)
            pos++;
        if (pos >= data.Length)
            throw new InvalidDataException("Unterminated ASCII string in OpenEXR header.");
        string s = Encoding.ASCII.GetString(data[start..pos]);
        pos++; // consume NUL
        return s;
    }

    private static int BytesPerSample(ExrPixelType type) => type switch
    {
        ExrPixelType.Half => 2,
        ExrPixelType.Float => 4,
        ExrPixelType.UInt => 4,
        _ => throw new InvalidDataException($"Unknown OpenEXR pixel type {(int)type}.")
    };

    private static float ReadSample(ReadOnlySpan<byte> bytes, ExrPixelType type) => type switch
    {
        ExrPixelType.Half => (float)BinaryPrimitives.ReadHalfLittleEndian(bytes),
        ExrPixelType.Float => BinaryPrimitives.ReadSingleLittleEndian(bytes),
        ExrPixelType.UInt => BinaryPrimitives.ReadUInt32LittleEndian(bytes) / (float)uint.MaxValue,
        _ => 0f
    };

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    private static void WriteAttribute(Stream s, string name, string type, byte[] value)
    {
        WriteNullTerminatedAscii(s, name);
        WriteNullTerminatedAscii(s, type);
        WriteInt32(s, value.Length);
        s.Write(value);
    }

    private static void WriteNullTerminatedAscii(Stream s, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        s.Write(bytes);
        s.WriteByte(0);
    }

    private static void WriteInt32(Stream s, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, value);
        s.Write(buf);
    }

    private static void WriteUInt32(Stream s, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        s.Write(buf);
    }
}
