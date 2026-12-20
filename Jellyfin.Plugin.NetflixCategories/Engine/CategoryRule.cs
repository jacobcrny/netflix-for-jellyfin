namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// A plain snapshot of a Category's rules, as evaluated by the <see cref="CategoryEngine"/>.
/// </summary>
/// <param name="ItemType">Configured item type filter (e.g. "Movie", "Series", "Both").</param>
/// <param name="Genres">Configured genres; an item matches when it has any of them.</param>
/// <param name="Tags">Configured tags; an item matches when it has any of them.</param>
/// <param name="MaxAgeDays">Maximum age in days, measured from the item's effective date.</param>
/// <param name="MinCommunityRating">Minimum community rating; items without a rating never match.</param>
/// <param name="SortBy">Sort mode: "CommunityRating", or anything else for premiere date.</param>
public sealed record CategoryRule(
    string ItemType,
    IReadOnlyCollection<string> Genres,
    IReadOnlyCollection<string> Tags,
    int? MaxAgeDays,
    float? MinCommunityRating,
    string SortBy);
