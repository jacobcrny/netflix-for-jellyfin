namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// A plain snapshot of a Category's rules, as evaluated by the <see cref="CategoryEngine"/>.
/// </summary>
/// <param name="ItemType">Configured item type filter (e.g. "Movie", "Series", "Both").</param>
/// <param name="Genres">Configured genres; an item matches when it has any of them.</param>
/// <param name="Tags">Configured tags; an item matches when it has any of them.</param>
/// <param name="MaxAgeDays">Maximum age in days, measured from the item's effective date.</param>
/// <param name="MinCommunityRating">Minimum community rating; items without a rating never match.</param>
/// <param name="SortBy">Sort mode: "PremiereDate" (default), "CommunityRating", "Alphabetical", or "Random" (reshuffled on every run).</param>
/// <param name="ExcludeGenres">Excluded genres; an item carrying any of them never matches.</param>
/// <param name="ExcludeTags">Excluded tags; an item carrying any of them never matches.</param>
/// <param name="YearMin">Earliest release year, inclusive; when a window is set, items without a premiere date never match.</param>
/// <param name="YearMax">Latest release year, inclusive; when a window is set, items without a premiere date never match.</param>
/// <param name="UnwatchedOnly">When true, only items that no user has Watched match.</param>
public sealed record CategoryRule(
    string ItemType,
    IReadOnlyCollection<string> Genres,
    IReadOnlyCollection<string> Tags,
    int? MaxAgeDays,
    float? MinCommunityRating,
    string SortBy,
    IReadOnlyCollection<string> ExcludeGenres,
    IReadOnlyCollection<string> ExcludeTags,
    int? YearMin,
    int? YearMax,
    bool UnwatchedOnly = false);
