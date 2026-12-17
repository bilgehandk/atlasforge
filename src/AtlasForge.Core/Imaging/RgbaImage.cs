namespace AtlasForge.Core.Imaging;

/// <summary>
/// Contiguous 8-bit-per-channel RGBA image buffer with exact sRGB/linear conversion lookup tables.
/// </summary>
public sealed class RgbaImage
{
    private static readonly float[] SrgbToLinearLut = BuildSrgbToLinearLut();

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public RgbaImage(int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        Width = width;
        Height = height;
        Pixels = new byte[width * height * 4];
    }

    public RgbaImage(int width, int height, byte[] pixels)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (pixels.Length != width * height * 4)
            throw new ArgumentException("Pixel buffer size does not match dimensions.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Index(int x, int y) => (y * Width + x) * 4;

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
        var dst = new RgbaImage(width, height);
        int rowBytes = width * 4;
        for (int row = 0; row < height; row++)
        {
            Buffer.BlockCopy(Pixels, ((y + row) * Width + x) * 4, dst.Pixels, row * rowBytes, rowBytes);
        }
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
            for (int x = 0; x < Width; x++)
            {
                int srcIdx = (y * Width + x) * 4;
                int dx = Height - 1 - y;
                int dy = x;
                int dstIdx = (dy * dst.Width + dx) * 4;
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
        for (int y = 0; y < src.Height; y++)
        {
            int ty = dstY + y;
            if ((uint)ty >= (uint)Height) continue;
            for (int x = 0; x < src.Width; x++)
            {
                int tx = dstX + x;
                if ((uint)tx >= (uint)Width) continue;
                int s = (y * src.Width + x) * 4;
                int d = (ty * Width + tx) * 4;
                Pixels[d] = src.Pixels[s];
                Pixels[d + 1] = src.Pixels[s + 1];
                Pixels[d + 2] = src.Pixels[s + 2];
                Pixels[d + 3] = src.Pixels[s + 3];
            }
        }
    }

    /// <summary>
    /// Converts an 8-bit sRGB channel to linear light [0, 1].
    /// </summary>
    public static float SrgbToLinear(byte value) => SrgbToLinearLut[value];

    /// <summary>
    /// Converts a linear light [0, 1] channel to 8-bit sRGB.
    /// </summary>
    public static byte LinearToSrgb(float linear)
    {
        float c = Math.Clamp(linear, 0f, 1f);
        float srgb = c <= 0.0031308f
            ? c * 12.92f
            : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(srgb * 255f), 0, 255);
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
}
