using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Processing;

/// <summary>
/// Strips empty transparent borders while preserving exact sub-pixel pivot coordinates.
/// </summary>
public sealed class AlphaThresholdTrimmer : ISpriteTrimmer
{
    public TrimmedSprite Trim(SpriteInput input, AtlasOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);

        var img = input.Image;
        float origPivotX = input.PivotNormalized.X * img.Width;
        float origPivotY = input.PivotNormalized.Y * img.Height;

        if (!options.EnableTrimming)
        {
            var copy = img.Clone();
            return new TrimmedSprite(
                input.Name,
                copy,
                img.Width,
                img.Height,
                new IntRect(0, 0, img.Width, img.Height),
                new Vec2(origPivotX, origPivotY),
                copy.ComputeContentHashHex(),
                [],
                input.IsGreyscale,
                input.SpriteId);
        }

        byte threshold = Math.Max((byte)1, options.TrimAlphaThreshold);
        int minX = img.Width;
        int minY = img.Height;
        int maxX = -1;
        int maxY = -1;

        for (int y = 0; y < img.Height; y++)
        {
            int row = y * img.Width * 4;
            for (int x = 0; x < img.Width; x++)
            {
                if (img.Pixels[row + x * 4 + 3] >= threshold)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            var emptyImg = img.Crop(0, 0, 1, 1);
            return new TrimmedSprite(
                input.Name,
                emptyImg,
                img.Width,
                img.Height,
                new IntRect(0, 0, 1, 1),
                new Vec2(origPivotX, origPivotY),
                emptyImg.ComputeContentHashHex(),
                [],
                input.IsGreyscale,
                input.SpriteId);
        }

        int trimW = maxX - minX + 1;
        int trimH = maxY - minY + 1;
        var trimRect = new IntRect(minX, minY, trimW, trimH);
        var cropped = img.Crop(minX, minY, trimW, trimH);
        var preservedPivot = new Vec2(origPivotX - minX, origPivotY - minY);

        return new TrimmedSprite(
            input.Name,
            cropped,
            img.Width,
            img.Height,
            trimRect,
            preservedPivot,
            cropped.ComputeContentHashHex(),
            [],
            input.IsGreyscale,
            input.SpriteId);
    }
}
