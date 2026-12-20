namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure selection engine for Categories: evaluates a Category's rules against item
/// snapshots and returns the ordered Matches. Its signatures contain no Jellyfin types.
/// </summary>
public static class CategoryEngine
{
    /// <summary>
    /// Selects the items that satisfy every rule of the category, in sort order,
    /// capped at <paramref name="maxItems"/> (clamped to the range 1-500).
    /// </summary>
    /// <param name="items">The candidate item snapshots.</param>
    /// <param name="rule">The category's rules.</param>
    /// <param name="maxItems">Maximum number of matches to return.</param>
    /// <param name="now">Current time, used as the reference for the age filter.</param>
    /// <returns>The matching items, ordered and capped.</returns>
    public static IReadOnlyList<ItemSnapshot> SelectMatches(
        IEnumerable<ItemSnapshot> items,
        CategoryRule rule,
        int maxItems,
        DateTime now)
    {
        var filtered = items.Where(item => MatchesItemType(item, rule.ItemType)
            && MatchesAny(item.Genres, rule.Genres)
            && MatchesAny(item.Tags, rule.Tags)
            && MatchesAge(item, rule.MaxAgeDays, now)
            && MatchesRating(item, rule.MinCommunityRating));

        var sorted = string.Equals(rule.SortBy, "CommunityRating", StringComparison.OrdinalIgnoreCase)
            ? filtered.OrderByDescending(i => i.CommunityRating ?? 0).ThenByDescending(GetPremiereOrCreatedDate)
            : filtered.OrderByDescending(GetPremiereOrCreatedDate).ThenByDescending(i => i.CommunityRating ?? 0);

        return sorted.Take(Math.Clamp(maxItems, 1, 500)).ToList();
    }

    private static DateTime GetPremiereOrCreatedDate(ItemSnapshot item)
    {
        return item.PremiereDate ?? item.DateCreated;
    }

    private static bool MatchesItemType(ItemSnapshot item, string itemType)
    {
        return itemType.Trim().ToLowerInvariant() switch
        {
            "movie" or "movies" => item.Kind == CategoryItemKind.Movie,
            "series" or "show" or "shows" => item.Kind == CategoryItemKind.Series,
            _ => true
        };
    }

    private static bool MatchesRating(ItemSnapshot item, float? minimumRating)
    {
        return !minimumRating.HasValue || (item.CommunityRating.HasValue && item.CommunityRating.Value >= minimumRating.Value);
    }

    private static bool MatchesAge(ItemSnapshot item, int? maxAgeDays, DateTime now)
    {
        if (!maxAgeDays.HasValue)
        {
            return true;
        }

        var date = GetPremiereOrCreatedDate(item);
        return date >= now.AddDays(-maxAgeDays.Value);
    }

    private static bool MatchesAny(IReadOnlyCollection<string> itemValues, IReadOnlyCollection<string> configuredValues)
    {
        if (configuredValues.Count == 0)
        {
            return true;
        }

        return itemValues.Any(itemValue => configuredValues.Any(configuredValue => string.Equals(itemValue, configuredValue, StringComparison.OrdinalIgnoreCase)));
    }
}
