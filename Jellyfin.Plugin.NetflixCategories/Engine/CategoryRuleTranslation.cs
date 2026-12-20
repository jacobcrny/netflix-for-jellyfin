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
    /// <see cref="CategoryEngine"/> evaluates.
    /// </summary>
    /// <param name="definition">The persisted category definition.</param>
    /// <returns>The Category's rule.</returns>
    public static CategoryRule Translate(CategoryDefinition definition) => new(
        definition.ItemType,
        definition.Genres,
        definition.Tags,
        definition.MaxAgeDays,
        definition.MinCommunityRating,
        definition.SortBy,
        definition.ExcludeGenres,
        definition.ExcludeTags,
        definition.YearMin,
        definition.YearMax,
        definition.UnwatchedOnly);
}