namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The interpreted meaning of a Category's configured item-type filter string.
/// <see cref="CategoryRuleTranslation"/> parses the persisted string into this
/// value; the engine consumes the value and never sees the string.
/// </summary>
public enum CategoryItemTypeFilter
{
    /// <summary>Only items of kind Movie match.</summary>
    Movie,

    /// <summary>Only items of kind Series match.</summary>
    Series,

    /// <summary>Both item kinds match; also the fallback for unknown filter strings.</summary>
    Both,
}

/// <summary>
/// The interpreted meaning of a Category's configured sort-mode string.
/// <see cref="CategoryRuleTranslation"/> parses the persisted string into this
/// value; the engine consumes the value and never sees the string.
/// </summary>
public enum CategorySortOrder
{
    /// <summary>Newest premiere (or created) date first; also the fallback for unknown sort strings.</summary>
    PremiereDate,

    /// <summary>Highest community rating first.</summary>
    CommunityRating,

    /// <summary>Name A-to-Z, case-insensitive.</summary>
    Alphabetical,

    /// <summary>Reshuffled on every run.</summary>
    Random,
}

/// <summary>
/// A plain snapshot of a Category's rules, as evaluated by the <see cref="CategoryEngine"/>.
/// Produced only by <see cref="CategoryRuleTranslation"/> from a persisted
/// <see cref="Configuration.CategoryDefinition"/>: string settings arrive already
/// interpreted.
/// </summary>
/// <param name="ItemType">The interpreted item-type filter.</param>
/// <param name="Genres">Configured genres; an item matches when it has any of them.</param>
/// <param name="Tags">Configured tags; an item matches when it has any of them.</param>
/// <param name="MaxAgeDays">Maximum age in days, measured from the item's effective date.</param>
/// <param name="MinCommunityRating">Minimum community rating; items without a rating never match.</param>
/// <param name="SortBy">The interpreted sort mode.</param>
/// <param name="ExcludeGenres">Excluded genres; an item carrying any of them never matches.</param>
/// <param name="ExcludeTags">Excluded tags; an item carrying any of them never matches.</param>
/// <param name="YearMin">Earliest release year, inclusive; when a window is set, items without a premiere date never match.</param>
/// <param name="YearMax">Latest release year, inclusive; when a window is set, items without a premiere date never match.</param>
/// <param name="UnwatchedOnly">When true, only items that no user has Watched match.</param>
public sealed record CategoryRule(
    CategoryItemTypeFilter ItemType,
    IReadOnlyCollection<string> Genres,
    IReadOnlyCollection<string> Tags,
    int? MaxAgeDays,
    float? MinCommunityRating,
    CategorySortOrder SortBy,
    IReadOnlyCollection<string> ExcludeGenres,
    IReadOnlyCollection<string> ExcludeTags,
    int? YearMin,
    int? YearMax,
    bool UnwatchedOnly = false);
