using System.IO;
using System.Reflection;

namespace Jellyfin.Plugin.NetflixCategories;

/// <summary>
/// Provides the embedded category poster images.
/// </summary>
public static class CategoryImages
{
    public const int Width = 500;

    public const int Height = 935;

    /// <summary>
    /// Fallback image key: the tile applied when a Managed Collection has no
    /// dedicated category artwork — including Recommendation Collections whose
    /// Seed poster cannot be resolved.
    /// </summary>
    public const string DefaultImageKey = "default";

    private static readonly Dictionary<string, string> ByCategoryName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["New Releases"] = "new-releases",
        ["Trending Now"] = "trending-now",
        ["Popular Movies"] = "popular-movies",
        ["Binge-Worthy Shows"] = "binge-worthy-shows",
        ["Action & Adventure"] = "action-adventure",
        ["Comedies"] = "comedies",
        ["Dramas"] = "dramas",
        ["Sci-Fi & Fantasy"] = "scifi-fantasy",
        ["Horror"] = "horror",
        ["Romance"] = "romance",
        ["Documentaries"] = "documentaries",
        ["Family & Kids"] = "family-kids"
    };

    private static string ResourceName(string key) => $"NetflixCategories/{key}.jpg";

    /// <summary>
    /// Gets the image key for a category name (falls back to <c>default</c>).
    /// </summary>
    /// <param name="categoryName">Category name.</param>
    /// <returns>Image resource key.</returns>
    public static string GetKeyForCategory(string categoryName)
    {
        if (ByCategoryName.TryGetValue(categoryName, out var key))
        {
            return key;
        }

        return DefaultImageKey;
    }

    /// <summary>
    /// Gets the raw image bytes for the given key.
    /// </summary>
    /// <param name="key">Image resource key.</param>
    /// <returns>Image bytes.</returns>
    public static byte[] GetImageBytes(string key)
    {
        var name = ResourceName(key);
        var stream = typeof(CategoryImages).Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            throw new InvalidOperationException($"Missing embedded image resource '{name}'.");
        }

        using var reader = new MemoryStream();
        stream.CopyTo(reader);
        return reader.ToArray();
    }
}
