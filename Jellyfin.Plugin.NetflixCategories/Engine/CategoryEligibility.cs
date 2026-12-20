namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure eligibility decisions for a build run, made over plain snapshots of the
/// configured Categories. A Disabled Category is frozen: its Managed Collection
/// is neither synced nor cleaned up, and stays as-is until the Category is
/// re-enabled or removed.
/// </summary>
public static class CategoryEligibility
{
    /// <summary>
    /// Returns the Categories eligible to take part in a run — the enabled ones —
    /// in configuration order. Disabled Categories are filtered out.
    /// </summary>
    /// <param name="categories">Snapshots of the configured Categories.</param>
    /// <returns>The eligible Category snapshots, in configuration order.</returns>
    public static IReadOnlyList<CategorySnapshot> GetEligible(IEnumerable<CategorySnapshot> categories)
    {
        return categories.Where(IsEligible).ToList();
    }

    /// <summary>
    /// Decides whether a Category takes part in a run. Disabled Categories are
    /// skipped entirely: no sync, no membership changes.
    /// </summary>
    /// <param name="category">The Category snapshot.</param>
    /// <returns><see langword="true"/> when the Category is enabled; otherwise <see langword="false"/>.</returns>
    public static bool IsEligible(CategorySnapshot category)
    {
        return category.Enabled;
    }

    /// <summary>
    /// Decides whether the Managed Collection whose source Category is
    /// <paramref name="categoryName"/> is a cleanup candidate. A Managed
    /// Collection is a candidate only when its Category no longer exists in the
    /// configuration. A Disabled Category still exists, so its Managed Collection
    /// is never a cleanup candidate — it stays frozen until the Category is
    /// re-enabled or removed.
    /// </summary>
    /// <param name="categories">Snapshots of the configured Categories.</param>
    /// <param name="categoryName">The source Category name recorded for the Managed Collection.</param>
    /// <returns><see langword="true"/> when the Category no longer exists in the configuration; otherwise <see langword="false"/>.</returns>
    public static bool IsCleanupCandidate(IEnumerable<CategorySnapshot> categories, string categoryName)
    {
        return !categories.Any(category => string.Equals(category.Name, categoryName, StringComparison.OrdinalIgnoreCase));
    }
}
