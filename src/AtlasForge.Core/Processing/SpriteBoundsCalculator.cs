using AtlasForge.Core.Models;

namespace AtlasForge.Core.Processing;

/// <summary>
/// Single-source-of-truth pivot, center-offset, and frustum culling bounds calculator.
/// Mirrors the invariant that rendered quads and culling bounding boxes MUST share exact pivot math,
/// preventing off-center sprites (e.g., bottom-middle characters) from popping out prematurely.
/// </summary>
public static class SpriteBoundsCalculator
{
    /// <summary>
    /// Transforms an unrotated trimmed-local pivot (top-left origin, Y-down) into packed atlas pixel coordinates,
    /// accounting for 90-degree clockwise atlas packing rotation: (x, y) -&gt; (trimHeight - y, x).
    /// </summary>
    public static Vec2 ComputeAtlasPivot(int trimmedHeight, Vec2 unrotatedPivotPixels, bool isRotated) =>
        isRotated
            ? new Vec2(trimmedHeight - unrotatedPivotPixels.Y, unrotatedPivotPixels.X)
            : unrotatedPivotPixels;

    /// <summary>
    /// Calculates pivot-relative culling bounds in Y-up engine space (Stride / Unity / Unreal convention).
    /// Handles empty/degenerate regions and non-finite inputs safely without producing NaN.
    /// </summary>
    public static SpriteCullingBounds Calculate(int trimmedWidth, int trimmedHeight, Vec2 preservedPivotPixels)
    {
        if (trimmedWidth <= 0 || trimmedHeight <= 0 ||
            !float.IsFinite(preservedPivotPixels.X) || !float.IsFinite(preservedPivotPixels.Y))
        {
            return new SpriteCullingBounds(
                new Vec2(0f, 0f),
                new Vec2(0f, 0f),
                new Vec2(0f, 0f),
                new Vec2(0f, 0f),
                0f);
        }

        float halfW = trimmedWidth * 0.5f;
        float halfH = trimmedHeight * 0.5f;

        // Top-left Y-down pivot -> Y-up offset from pivot to sprite center:
        // e.g. 1920x1080 with bottom-middle pivot (960, 1080) -> centerOffset = (0, +540).
        float offsetX = halfW - preservedPivotPixels.X;
        float offsetY = preservedPivotPixels.Y - halfH;

        var centerOffset = new Vec2(offsetX, offsetY);
        var centerOffsetNorm = new Vec2(offsetX / trimmedWidth, offsetY / trimmedHeight);
        var localMin = new Vec2(offsetX - halfW, offsetY - halfH);
        var localMax = new Vec2(offsetX + halfW, offsetY + halfH);

        // Camera-independent billboard bounding sphere radius around the pivot:
        // covers any 3D orientation when rotating the quad to face the camera.
        float maxExtentX = MathF.Abs(offsetX) + halfW;
        float maxExtentY = MathF.Abs(offsetY) + halfH;
        float billboardRadius = MathF.Sqrt(maxExtentX * maxExtentX + maxExtentY * maxExtentY);

        return new SpriteCullingBounds(
            centerOffset,
            centerOffsetNorm,
            localMin,
            localMax,
            billboardRadius);
    }

    public static SpriteCullingBounds CalculateForPackedSprite(PackedSprite sprite)
    {
        ArgumentNullException.ThrowIfNull(sprite);
        return Calculate(sprite.TrimRect.Width, sprite.TrimRect.Height, sprite.PreservedPivotPixels);
    }

    public static SpriteCullingBounds CalculateForAlias(SpriteAlias alias)
    {
        ArgumentNullException.ThrowIfNull(alias);
        return Calculate(alias.TrimRect.Width, alias.TrimRect.Height, alias.PreservedPivotPixels);
    }
}
