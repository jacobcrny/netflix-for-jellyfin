namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// One planned Recommendation Collection for one user's Seed: the private,
/// user-scoped playlist to build and its similarity-ranked, capped member ids.
/// The plan is pure data — creating, updating, or deleting the playlist is the
/// reconciliation step's job. Deliberately carries no provider id: playlists
/// have no poster chain.
/// </summary>
/// <param name="UserId">Id of the user the playlist belongs to and is private to.</param>
/// <param name="SeedId">Id of the Seed item the playlist is grounded in.</param>
/// <param name="SeedTitle">Display name of the Seed item, with provider-ID metadata suffixes stripped; interpolated into the playlist name.</param>
/// <param name="PlaylistName">The playlist name to use: "{User} — Because You Watched {SeedTitle}" (em dash), composed by <see cref="ProvenanceSource.RecommendationCollectionName"/> from the user's display name; the username prefix is omitted when the display name is missing.</param>
/// <param name="MemberIds">Ranked member item ids: similarity-ranked, drawn only from the user's own unwatched pool, capped at <see cref="RecommendationPlanner.RecommendationMemberCap"/>.</param>
public sealed record RecommendationCollectionPlan(
    Guid UserId,
    Guid SeedId,
    string SeedTitle,
    string PlaylistName,
    IReadOnlyList<Guid> MemberIds);