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
/// <param name="Watched">Whether at least one user has played the item (any-user semantics; decided by the <see cref="WatchedPolicy"/> from per-user playback records).</param>
/// <param name="LastPlayed">When the item was last played, as the maximum across users and episodes, if known. Recorded from the any-user <see cref="WatchedState"/>; the per-user recommendation planner reads per-user timestamps from <see cref="UserWatchedState"/> instead. Trailing member with a default so existing construction sites keep compiling.</param>
/// <param name="Persons">Cast and crew person names credited to the item, used for similarity scoring; null or empty when unknown. Trailing member with a default so existing construction sites keep compiling.</param>
public sealed record ItemSnapshot(
    Guid Id,
    CategoryItemKind Kind,
    string Name,
    IReadOnlyCollection<string> Genres,
    IReadOnlyCollection<string> Tags,
    DateTime? PremiereDate,
    DateTime DateCreated,
    float? CommunityRating,
    bool Watched = false,
    DateTime? LastPlayed = null,
    IReadOnlyCollection<string>? Persons = null);
