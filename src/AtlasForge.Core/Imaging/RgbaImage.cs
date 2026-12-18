using System.Buffers.Binary;
using System.Security.Cryptography;

namespace AtlasForge.Core.Imaging;

/// <summary>
/// Contiguous 8-bit-per-channel RGBA image buffer with LUT-accelerated sRGB/linear conversions.
/// </summary>
public sealed class RgbaImage
{
    private const int LinearLutSize = 4096;
    private static readonly float[] SrgbToLinearLut = BuildSrgbToLinearLut();
    private static readonly byte[] LinearToSrgbLut = BuildLinearToSrgbLut();

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public RgbaImage(int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        Width = width;
        Height = height;
        Pixels = new byte[checked(width * height * 4)];
    }

    public RgbaImage(int width, int height, byte[] pixels)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        ArgumentNullException.ThrowIfNull(pixels);
        int expected = checked(width * height * 4);
        if (pixels.Length != expected)
            throw new ArgumentException($"Pixel buffer length ({pixels.Length}) does not match {width}x{height}x4 ({expected}).", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public (byte R, byte G, byte B, byte A) GetPixel(int x, int y)
    {
        int i = (y * Width + x) * 4;
        return (Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]);
    }

    public void SetPixel(int x, int y, byte r, byte g, byte b, byte a)
    {
        int i = (y * Width + x) * 4;
        Pixels[i] = r;
        Pixels[i + 1] = g;
        Pixels[i + 2] = b;
        Pixels[i + 3] = a;
    }

    public RgbaImage Clone()
    {
        var copy = new byte[Pixels.Length];
        Buffer.BlockCopy(Pixels, 0, copy, 0, Pixels.Length);
        return new RgbaImage(Width, Height, copy);
    }

    public RgbaImage Crop(int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || width <= 0 || height <= 0 || x + width > Width || y + height > Height)
            throw new ArgumentOutOfRangeException(nameof(width), $"Crop rect ({x},{y},{width},{height}) out of bounds for {Width}x{Height}.");

        var dst = new RgbaImage(width, height);
        int rowBytes = width * 4;
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(Pixels, ((y + row) * Width + x) * 4, dst.Pixels, row * rowBytes, rowBytes);
        return dst;
    }

    /// <summary>
    /// Rotates image 90 degrees clockwise: (x, y) -> (Height - 1 - y, x).
    /// </summary>
    public RgbaImage Rotate90Clockwise()
    {
        var dst = new RgbaImage(Height, Width);
        for (int y = 0; y < Height; y++)
        {
            int dx = Height - 1 - y;
            int srcRow = y * Width * 4;
            for (int x = 0; x < Width; x++)
            {
                int srcIdx = srcRow + x * 4;
                int dstIdx = (x * dst.Width + dx) * 4;
                dst.Pixels[dstIdx] = Pixels[srcIdx];
                dst.Pixels[dstIdx + 1] = Pixels[srcIdx + 1];
                dst.Pixels[dstIdx + 2] = Pixels[srcIdx + 2];
                dst.Pixels[dstIdx + 3] = Pixels[srcIdx + 3];
            }
        }
        return dst;
    }

    public void Blit(RgbaImage src, int dstX, int dstY)
    {
        ArgumentNullException.ThrowIfNull(src);
        int srcStartX = dstX < 0 ? -dstX : 0;
        int srcStartY = dstY < 0 ? -dstY : 0;
        int copyW = Math.Min(src.Width - srcStartX, Width - Math.Max(0, dstX));
        int copyH = Math.Min(src.Height - srcStartY, Height - Math.Max(0, dstY));
        if (copyW <= 0 || copyH <= 0)
            return;

        int targetX = Math.Max(0, dstX);
        int targetY = Math.Max(0, dstY);
        int rowBytes = copyW * 4;

        for (int row = 0; row < copyH; row++)
        {
            int srcOffset = ((srcStartY + row) * src.Width + srcStartX) * 4;
            int dstOffset = ((targetY + row) * Width + targetX) * 4;
            Buffer.BlockCopy(src.Pixels, srcOffset, Pixels, dstOffset, rowBytes);
        }
    }

    public string ComputeContentHashHex()
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header[..4], Width);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..8], Height);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hasher.AppendData(header);
        hasher.AppendData(Pixels);
        return Convert.ToHexString(hasher.GetHashAndReset());
    }

    public static float SrgbToLinear(byte value) => SrgbToLinearLut[value];

    public static byte LinearToSrgb(float linear)
    {
        if (!(linear > 0f)) return 0; // handles <= 0 and NaN safely
        if (linear >= 1f) return 255;
        int idx = (int)(linear * (LinearLutSize - 1) + 0.5f);
        return LinearToSrgbLut[idx];
    }

    private static float[] BuildSrgbToLinearLut()
    {
        var lut = new float[256];
        for (int i = 0; i < 256; i++)
        {
            float s = i / 255f;
            lut[i] = s <= 0.04045f
                ? s / 12.92f
                : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
        }
        return lut;
    }

    private static byte[] BuildLinearToSrgbLut()
    {
        var lut = new byte[LinearLutSize];
        for (int i = 0; i < LinearLutSize; i++)
        {
            float c = i / (float)(LinearLutSize - 1);
            float srgb = c <= 0.0031308f
                ? c * 12.92f
                : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
            lut[i] = (byte)Math.Clamp((int)MathF.Round(srgb * 255f), 0, 255);
        }
        return lut;
    }
}
