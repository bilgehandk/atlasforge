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
        var img = input.Image;
        float origPivotX = input.PivotNormalized.X * img.Width;
        float origPivotY = input.PivotNormalized.Y * img.Height;

        if (!options.EnableTrimming)
        {
            return new TrimmedSprite(
                input.Name,
                img.Clone(),
                img.Width,
                img.Height,
                new IntRect(0, 0, img.Width, img.Height),
                new Vec2(origPivotX, origPivotY));
        }

        int minX = img.Width;
        int minY = img.Height;
        int maxX = -1;
        int maxY = -1;
        byte threshold = options.TrimAlphaThreshold;

        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                byte a = img.Pixels[(y * img.Width + x) * 4 + 3];
                if (a >= threshold)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        // Fully transparent fallback: keep 1x1 transparent pixel
        if (maxX < minX || maxY < minY)
        {
            var emptyRect = new IntRect(0, 0, 1, 1);
            return new TrimmedSprite(
                input.Name,
                img.Crop(0, 0, 1, 1),
                img.Width,
                img.Height,
                emptyRect,
                new Vec2(origPivotX, origPivotY));
        }

        int trimW = maxX - minX + 1;
        int trimH = maxY - minY + 1;
        var trimRect = new IntRect(minX, minY, trimW, trimH);
        var cropped = img.Crop(minX, minY, trimW, trimH);

        // Preserve exact pivot relative to the trimmed top-left corner
        var preservedPivot = new Vec2(origPivotX - minX, origPivotY - minY);

        return new TrimmedSprite(
            input.Name,
            cropped,
            img.Width,
            img.Height,
            trimRect,
            preservedPivot);
    }
}
