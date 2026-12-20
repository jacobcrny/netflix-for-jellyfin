namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure selection engine for Categories: evaluates a Category's rules against item
/// snapshots and returns the ordered Matches. Its signatures contain no Jellyfin types.
/// </summary>
public static class CategoryEngine
{
    /// <summary>
    /// Selects the items that satisfy every rule of the category, in sort order,
    /// capped at <paramref name="maxItems"/> (clamped by <see cref="MemberCap.Clamp"/>).
    /// </summary>
    /// <param name="items">The candidate item snapshots.</param>
    /// <param name="rule">The category's rules.</param>
    /// <param name="maxItems">Maximum number of matches to return.</param>
    /// <param name="now">Current time: the age filter's reference, and the Random sort's reshuffle seed.</param>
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
            && MatchesNone(item.Genres, rule.ExcludeGenres)
            && MatchesNone(item.Tags, rule.ExcludeTags)
            && MatchesAge(item, rule.MaxAgeDays, now)
            && MatchesYearWindow(item, rule.YearMin, rule.YearMax)
            && MatchesRating(item, rule.MinCommunityRating)
            && MatchesUnwatchedOnly(item, rule.UnwatchedOnly));

        IEnumerable<ItemSnapshot> sorted = SortKey(rule.SortBy) switch
        {
            "communityrating" => filtered.OrderByDescending(i => i.CommunityRating ?? 0).ThenByDescending(GetPremiereOrCreatedDate),
            "alphabetical" => filtered.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            "random" => Shuffle(filtered.ToList(), now),
            _ => filtered.OrderByDescending(GetPremiereOrCreatedDate).ThenByDescending(i => i.CommunityRating ?? 0)
        };

        return sorted.Take(MemberCap.Clamp(maxItems)).ToList();
    }

    private static string SortKey(string? sortBy) => (sortBy ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>
    /// Fisher-Yates shuffle seeded from the run's reference time, so each run
    /// (a distinct <paramref name="now"/>) yields a different ordering while the
    /// same run stays reproducible. The ordering is deliberately not a stable
    /// hash of item identity.
    /// </summary>
    private static List<ItemSnapshot> Shuffle(List<ItemSnapshot> items, DateTime now)
    {
        var seed = unchecked((int)(now.Ticks ^ (now.Ticks >> 32)));
        var random = new Random(seed);
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }

        return items;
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

    /// <summary>
    /// Applies the inclusive release-year window against the premiere-date year.
    /// With no window configured every item passes; with a window set, items
    /// without a premiere date are excluded (a year cannot be verified).
    /// </summary>
    private static bool MatchesYearWindow(ItemSnapshot item, int? yearMin, int? yearMax)
    {
        if (!yearMin.HasValue && !yearMax.HasValue)
        {
            return true;
        }

        var year = item.PremiereDate?.Year;
        if (year is null)
        {
            return false;
        }

        return (!yearMin.HasValue || year.Value >= yearMin.Value)
            && (!yearMax.HasValue || year.Value <= yearMax.Value);
    }

    private static bool MatchesUnwatchedOnly(ItemSnapshot item, bool unwatchedOnly)
    {
        return !unwatchedOnly || !item.Watched;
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

    /// <summary>
    /// Exclusion counterpart of <see cref="MatchesAny"/>: no configured exclusions
    /// keeps everything; an item is dropped when it carries ANY excluded value.
    /// </summary>
    private static bool MatchesNone(IReadOnlyCollection<string> itemValues, IReadOnlyCollection<string> excludedValues)
    {
        return excludedValues.Count == 0 || !MatchesAny(itemValues, excludedValues);
    }
}
