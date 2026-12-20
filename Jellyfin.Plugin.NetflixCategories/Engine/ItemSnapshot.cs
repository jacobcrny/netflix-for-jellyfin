namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The library item kinds the Category Engine understands.
/// </summary>
public enum CategoryItemKind
{
    /// <summary>A movie.</summary>
    Movie,

    /// <summary>A TV series.</summary>
    Series,
}

/// <summary>
/// A plain snapshot of a library item, as seen by the <see cref="CategoryEngine"/>.
/// </summary>
/// <param name="Id">Identifier of the source library item.</param>
/// <param name="Kind">Item kind.</param>
/// <param name="Name">Display name, used by the Alphabetical sort.</param>
/// <param name="Genres">Genres attached to the item.</param>
/// <param name="Tags">Tags attached to the item.</param>
/// <param name="PremiereDate">Premiere date, if known; its year drives the release-year window.</param>
/// <param name="DateCreated">Creation date, used when no premiere date is known.</param>
/// <param name="CommunityRating">Community rating, if any.</param>
/// <param name="Watched">Whether at least one user has played the item (any-user semantics; computed by the adapter).</param>
public sealed record ItemSnapshot(
    Guid Id,
    CategoryItemKind Kind,
    string Name,
    IReadOnlyCollection<string> Genres,
    IReadOnlyCollection<string> Tags,
    DateTime? PremiereDate,
    DateTime DateCreated,
    float? CommunityRating,
    bool Watched = false);
