using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Models;

namespace AtlasForge.Core.Processing;

/// <summary>
/// Content-addressable SHA-256 deduplicator: identical trimmed sprites pack once and share
/// a single GPU texture slot while preserving every alias name, trim rect, and pivot.
/// </summary>
public sealed class Sha256SpriteDeduplicator : ISpriteDeduplicator
{
    public IReadOnlyList<TrimmedSprite> Deduplicate(
        IReadOnlyList<TrimmedSprite> sprites,
        AtlasOptions options,
        out int duplicateCount)
    {
        duplicateCount = 0;
        if (!options.EnableDeduplication || sprites.Count <= 1)
            return sprites;

        var uniqueList = new List<TrimmedSprite>(sprites.Count);
        var hashToIndex = new Dictionary<string, int>(sprites.Count, StringComparer.Ordinal);
        var aliasLists = new List<List<SpriteAlias>>(sprites.Count);

        foreach (var sprite in sprites)
        {
            string hash = string.IsNullOrEmpty(sprite.ContentHash)
                ? sprite.Image.ComputeContentHashHex()
                : sprite.ContentHash;

            if (hashToIndex.TryGetValue(hash, out int existingIdx))
            {
                var aliasBounds = SpriteBoundsCalculator.Calculate(
                    sprite.TrimRect.Width, sprite.TrimRect.Height, sprite.PreservedPivotPixels);
                aliasLists[existingIdx].Add(new SpriteAlias(
                    sprite.Name,
                    sprite.OriginalWidth,
                    sprite.OriginalHeight,
                    sprite.TrimRect,
                    sprite.PreservedPivotPixels,
                    sprite.SpriteId,
                    aliasBounds));
                uniqueList[existingIdx] = uniqueList[existingIdx] with
                {
                    IsGreyscale = uniqueList[existingIdx].IsGreyscale && sprite.IsGreyscale
                };
                duplicateCount++;
            }
            else
            {
                hashToIndex[hash] = uniqueList.Count;
                uniqueList.Add(sprite with { ContentHash = hash });
                aliasLists.Add([]);
            }
        }

        for (int i = 0; i < uniqueList.Count; i++)
        {
            if (aliasLists[i].Count > 0)
                uniqueList[i] = uniqueList[i] with { Aliases = aliasLists[i] };
        }

        return uniqueList;
    }
}
