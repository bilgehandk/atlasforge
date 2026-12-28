using System.Buffers.Binary;
using System.Text;

namespace AtlasForge.Core.Imaging;

public sealed record Ktx2ValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    Ktx2HeaderInfo? Header);

/// <summary>
/// Strict Khronos KTX 2.0 binary container validator checking magic identifier, header invariants,
/// level index alignment &amp; smallest-to-largest storage ordering, DFD v1.3 transfer/sample consistency
/// (including sRGB alpha LINEAR qualifier), and UTF-8 sorted Key/Value Data with KTXswizzle syntax checks.
/// </summary>
public static class Ktx2Validator
{
    public static Ktx2ValidationResult Validate(ReadOnlySpan<byte> data)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (data.Length < Ktx2Codec.HeaderSize)
        {
            errors.Add($"File length {data.Length} is smaller than the 80-byte KTX2 header.");
            return new Ktx2ValidationResult(false, errors, warnings, null);
        }

        if (!data[..12].SequenceEqual(Ktx2Codec.MagicIdentifier))
            errors.Add("Invalid 12-byte KTX 2.0 file identifier.");

        var header = Ktx2Codec.ReadHeader(data);

        if (header.PixelWidth == 0)
            errors.Add("pixelWidth must be greater than 0.");
        if (header.FaceCount is not (1 or 6))
            errors.Add($"faceCount must be 1 or 6, found {header.FaceCount}.");

        uint maxDim = Math.Max(1u, Math.Max(header.PixelWidth, Math.Max(header.PixelHeight, header.PixelDepth)));
        uint maxAllowedLevels = (uint)Math.Floor(Math.Log2(maxDim)) + 1u;
        uint effectiveLevels = Math.Max(1u, header.LevelCount);
        if (header.LevelCount > maxAllowedLevels)
            errors.Add($"levelCount ({header.LevelCount}) exceeds maximum mip levels ({maxAllowedLevels}) for dimension {maxDim}.");

        int expectedBpp = header.VkFormat switch
        {
            Ktx2VkFormat.R8Unorm => 1,
            Ktx2VkFormat.R8G8B8A8Unorm or Ktx2VkFormat.R8G8B8A8Srgb => 4,
            _ => 0
        };

        if (expectedBpp == 0)
            errors.Add($"Unsupported or unknown vkFormat {(uint)header.VkFormat}.");
        else if (header.TypeSize != 1)
            errors.Add($"typeSize must be 1 for format {header.VkFormat}, found {header.TypeSize}.");

        if (header.SupercompressionScheme is Ktx2SupercompressionScheme.None or Ktx2SupercompressionScheme.Zlib)
        {
            if (header.SgdByteLength != 0 || header.SgdByteOffset != 0)
                errors.Add("sgdByteOffset and sgdByteLength must be 0 when supercompressionScheme is NONE or ZLIB.");
        }

        long levelIndexEnd = Ktx2Codec.HeaderSize + (long)effectiveLevels * Ktx2Codec.LevelIndexEntrySize;
        if (data.Length < levelIndexEnd)
        {
            errors.Add($"File truncated inside level index (expected at least {levelIndexEnd} bytes).");
            return new Ktx2ValidationResult(false, errors, warnings, header);
        }

        // Validate DFD
        ValidateDfd(data, header, expectedBpp, errors);

        // Validate KVD
        ValidateKvd(data, header, errors, warnings);

        // Validate level index offsets, bounds, alignment, and smallest-to-largest order
        var levels = Ktx2Codec.ReadLevelIndex(data, (int)effectiveLevels);
        ulong minPayloadStart = Math.Max(
            (ulong)header.DfdByteOffset + header.DfdByteLength,
            header.KvdByteLength > 0 ? (ulong)header.KvdByteOffset + header.KvdByteLength : 0ul);

        for (int level = 0; level < levels.Count; level++)
        {
            var entry = levels[level];
            if (entry.ByteOffset < minPayloadStart)
                errors.Add($"Level {level} byteOffset ({entry.ByteOffset}) overlaps header/DFD/KVD metadata ending at {minPayloadStart}.");

            if (entry.ByteOffset > (ulong)data.Length || entry.ByteLength > (ulong)data.Length - entry.ByteOffset)
                errors.Add($"Level {level} range [{entry.ByteOffset}, +{entry.ByteLength}] exceeds file length {data.Length}.");

            if (expectedBpp > 0)
            {
                uint mipW = Math.Max(1u, header.PixelWidth >> level);
                uint mipH = Math.Max(1u, Math.Max(1u, header.PixelHeight) >> level);
                ulong expectedUncomp = (ulong)mipW * mipH * (ulong)expectedBpp * Math.Max(1u, header.LayerCount) * header.FaceCount;
                if (entry.UncompressedByteLength != expectedUncomp)
                    errors.Add($"Level {level} uncompressedByteLength ({entry.UncompressedByteLength}) does not match expected {expectedUncomp}.");
            }

            if (header.SupercompressionScheme == Ktx2SupercompressionScheme.None)
            {
                if (entry.ByteLength != entry.UncompressedByteLength)
                    errors.Add($"Level {level} byteLength ({entry.ByteLength}) must equal uncompressedByteLength ({entry.UncompressedByteLength}) when supercompressionScheme is NONE.");
                if ((entry.ByteOffset & 3ul) != 0)
                    errors.Add($"Level {level} byteOffset ({entry.ByteOffset}) is not 4-byte aligned.");
            }

            if (level > 0)
            {
                // KTX 2.0 §3.11: level i (smaller mip) MUST be stored before level i-1 (larger mip).
                var largerLevel = levels[level - 1];
                if (entry.ByteOffset + entry.ByteLength > largerLevel.ByteOffset)
                    errors.Add($"Mip storage order violation: level {level} end ({entry.ByteOffset + entry.ByteLength}) must not exceed level {level - 1} offset ({largerLevel.ByteOffset}).");
            }
        }

        return new Ktx2ValidationResult(errors.Count == 0, errors, warnings, header);
    }

    public static bool IsValidSwizzle(string swizzle)
    {
        if (swizzle.Length != 4)
            return false;
        foreach (char c in swizzle)
        {
            if (c is not ('r' or 'g' or 'b' or 'a' or '0' or '1'))
                return false;
        }
        return true;
    }

    private static void ValidateDfd(ReadOnlySpan<byte> data, Ktx2HeaderInfo header, int expectedBpp, List<string> errors)
    {
        if (header.DfdByteLength < 28)
        {
            errors.Add($"dfdByteLength ({header.DfdByteLength}) is too small for a Basic DFD block.");
            return;
        }

        if ((header.DfdByteOffset & 3u) != 0)
            errors.Add($"dfdByteOffset ({header.DfdByteOffset}) must be 4-byte aligned.");

        if ((ulong)header.DfdByteOffset + header.DfdByteLength > (ulong)data.Length)
        {
            errors.Add("DFD block extends beyond end of file.");
            return;
        }

        var dfd = data.Slice((int)header.DfdByteOffset, (int)header.DfdByteLength);
        uint dfdTotalSize = BinaryPrimitives.ReadUInt32LittleEndian(dfd.Slice(0, 4));
        if (dfdTotalSize != header.DfdByteLength)
            errors.Add($"DFD totalSize ({dfdTotalSize}) does not match header dfdByteLength ({header.DfdByteLength}).");

        uint word0 = BinaryPrimitives.ReadUInt32LittleEndian(dfd.Slice(4, 4));
        uint word1 = BinaryPrimitives.ReadUInt32LittleEndian(dfd.Slice(8, 4));
        uint vendorId = word0 & 0x1FFFFu;
        uint descriptorType = word0 >> 17;
        uint versionNumber = word1 & 0xFFFFu;
        uint blockSize = word1 >> 16;

        if (vendorId != 0 || descriptorType != 0)
            errors.Add($"Expected Khronos Basic DFD (vendorId=0, type=0), found vendorId={vendorId}, type={descriptorType}.");
        if (versionNumber != 2)
            errors.Add($"Expected DFD version 2 (v1.3), found {versionNumber}.");
        if (blockSize + 4 != dfdTotalSize || blockSize < 24 || ((blockSize - 24) % 16) != 0)
            errors.Add($"Invalid DFD descriptorBlockSize ({blockSize}).");

        byte colorModel = dfd[12];
        byte transfer = dfd[14];
        byte bytesPlane0 = dfd[20];
        if (colorModel != Ktx2Codec.KhrDfModelRgbsda)
            errors.Add($"Expected DFD colorModel RGBSDA (1), found {colorModel}.");

        if (expectedBpp > 0 && bytesPlane0 != expectedBpp)
            errors.Add($"DFD bytesPlane0 ({bytesPlane0}) does not match format texel size ({expectedBpp}).");

        int sampleCount = (int)((blockSize - 24) / 16);
        if (expectedBpp > 0 && sampleCount != expectedBpp)
            errors.Add($"DFD sample count ({sampleCount}) does not match channel count ({expectedBpp}).");

        if (header.VkFormat == Ktx2VkFormat.R8G8B8A8Srgb)
        {
            if (transfer != Ktx2Codec.KhrDfTransferSrgb)
                errors.Add($"VK_FORMAT_R8G8B8A8_SRGB requires DFD transfer KHR_DF_TRANSFER_SRGB (2), found {transfer}.");
            if (sampleCount == 4 && 28 + 3 * 16 + 3 < dfd.Length)
            {
                byte alphaChannelType = dfd[28 + 3 * 16 + 3];
                if ((alphaChannelType & Ktx2Codec.KhrDfSampleDatatypeLinear) == 0)
                    errors.Add("VK_FORMAT_R8G8B8A8_SRGB alpha sample must set KHR_DF_SAMPLE_DATATYPE_LINEAR (0x10).");
            }
        }
        else if (header.VkFormat is Ktx2VkFormat.R8G8B8A8Unorm or Ktx2VkFormat.R8Unorm)
        {
            if (transfer != Ktx2Codec.KhrDfTransferLinear)
                errors.Add($"{header.VkFormat} requires DFD transfer KHR_DF_TRANSFER_LINEAR (1), found {transfer}.");
        }
    }

    private static void ValidateKvd(ReadOnlySpan<byte> data, Ktx2HeaderInfo header, List<string> errors, List<string> warnings)
    {
        if (header.KvdByteLength == 0)
        {
            if (header.KvdByteOffset != 0)
                errors.Add("kvdByteOffset must be 0 when kvdByteLength is 0.");
            return;
        }

        if ((header.KvdByteOffset & 3u) != 0)
            errors.Add($"kvdByteOffset ({header.KvdByteOffset}) must be 4-byte aligned.");
        if ((ulong)header.KvdByteOffset + header.KvdByteLength > (ulong)data.Length)
        {
            errors.Add("KVD block extends beyond end of file.");
            return;
        }

        int pos = (int)header.KvdByteOffset;
        int end = pos + (int)header.KvdByteLength;
        byte[]? prevKeyBytes = null;

        while (pos < end)
        {
            if (pos + 4 > end)
            {
                errors.Add("Truncated KVD entry length.");
                break;
            }

            uint entryLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
            pos += 4;
            if (entryLen == 0 || pos + entryLen > end)
            {
                errors.Add($"Invalid KVD entry length ({entryLen}).");
                break;
            }

            var entrySpan = data.Slice(pos, (int)entryLen);
            int nul = entrySpan.IndexOf((byte)0);
            if (nul <= 0)
            {
                errors.Add("KVD entry is missing a non-empty NUL-terminated key.");
            }
            else
            {
                var keyBytes = entrySpan[..nul];
                if (prevKeyBytes is not null && prevKeyBytes.AsSpan().SequenceCompareTo(keyBytes) >= 0)
                    errors.Add("KVD keys are not strictly sorted in ascending UTF-8 byte order.");
                prevKeyBytes = keyBytes.ToArray();

                string key = Encoding.UTF8.GetString(keyBytes);
                var valSpan = entrySpan[(nul + 1)..];
                if (key == "KTXswizzle")
                {
                    if (valSpan.Length != 5 || valSpan[4] != 0)
                    {
                        errors.Add("KTXswizzle value must be 4 ASCII characters followed by a NUL terminator.");
                    }
                    else
                    {
                        string swizzle = Encoding.ASCII.GetString(valSpan[..4]);
                        if (!IsValidSwizzle(swizzle))
                            errors.Add($"Invalid KTXswizzle '{swizzle}'. Allowed characters are r, g, b, a, 0, 1.");
                    }
                }
            }

            pos += (int)entryLen;
            int pad = (4 - ((int)entryLen & 3)) & 3;
            for (int p = 0; p < pad && pos < end; p++, pos++)
            {
                if (data[pos] != 0)
                    warnings.Add("Non-zero KVD alignment padding byte detected.");
            }
        }
    }
}
