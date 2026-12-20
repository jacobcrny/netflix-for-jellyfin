using Jellyfin.Plugin.NetflixCategories.Configuration;

namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The single translation from a persisted <see cref="CategoryDefinition"/> to the
/// engine's <see cref="CategoryRule"/>: the one place the rule shape is converted
/// and the meaning of the rule's string settings lives. Pure — no Jellyfin SDK
/// types — so it belongs on the Engine seam beside the rule it produces.
/// </summary>
public static class CategoryRuleTranslation
{
    /// <summary>
    /// Translates a persisted Category definition into the rule the
    /// <see cref="CategoryEngine"/> evaluates, interpreting the rule's string
    /// settings (item-type filter and sort mode) on the way.
    /// </summary>
    /// <param name="definition">The persisted category definition.</param>
    /// <returns>The Category's rule.</returns>
    public static CategoryRule Translate(CategoryDefinition definition) => new(
        ParseItemType(definition.ItemType),
        definition.Genres,
        definition.Tags,
        definition.MaxAgeDays,
        definition.MinCommunityRating,
        ParseSortOrder(definition.SortBy),
        definition.ExcludeGenres,
        definition.ExcludeTags,
        definition.YearMin,
        definition.YearMax,
        definition.UnwatchedOnly);

    /// <summary>
    /// Interprets the persisted item-type filter string: "Movie"/"Movies" selects
    /// movies, "Series"/"Show"/"Shows" selects series, and anything else —
    /// including "Both", empty, or unknown strings — selects both kinds. Matching
    /// is case- and whitespace-insensitive.
    /// </summary>
    private static CategoryItemTypeFilter ParseItemType(string? itemType) =>
        (itemType ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "movie" or "movies" => CategoryItemTypeFilter.Movie,
            "series" or "show" or "shows" => CategoryItemTypeFilter.Series,
            _ => CategoryItemTypeFilter.Both,
        };

    /// <summary>
    /// Interprets the persisted sort-mode string: "CommunityRating",
    /// "Alphabetical", and "Random" select their mode; anything else — including
    /// empty or unknown strings — falls back to newest-first premiere order.
    /// Matching is case- and whitespace-insensitive.
    /// </summary>
    private static CategorySortOrder ParseSortOrder(string? sortBy) =>
        (sortBy ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "communityrating" => CategorySortOrder.CommunityRating,
            "alphabetical" => CategorySortOrder.Alphabetical,
            "random" => CategorySortOrder.Random,
            _ => CategorySortOrder.PremiereDate,
        };
}