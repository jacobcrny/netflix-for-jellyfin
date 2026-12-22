namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// One planned Recommendation Collection for one user's Seed: the
/// household-visible BoxSet to build and its similarity-ranked, capped member
/// ids. The plan is pure data — creating, synchronizing, or deleting the
/// BoxSet is the recommendation writer's job. Deliberately carries no provider
/// id: the poster chain reads provider ids at write time from the Seed's
/// library item, never from a plan, snapshot, or registry entry.
/// </summary>
/// <param name="UserId">Id of the user the collection is grounded in; the BoxSet itself is household-visible.</param>
/// <param name="SeedId">Id of the Seed item the collection is grounded in.</param>
/// <param name="SeedTitle">Display name of the Seed item, with provider-ID metadata suffixes stripped; recorded as the registry entry's Seed source name.</param>
/// <param name="CollectionName">The BoxSet name to use: "{User} — Because You Watched {SeedTitle}" (em dash), composed by <see cref="ProvenanceSource.RecommendationCollectionName"/> from the user's display name; the username prefix is omitted when the display name is missing.</param>
/// <param name="MemberIds">Ranked member item ids: similarity-ranked, drawn only from the user's own unwatched pool, capped at <see cref="RecommendationPlanner.RecommendationMemberCap"/>.</param>
public sealed record RecommendationCollectionPlan(
    Guid UserId,
    Guid SeedId,
    string SeedTitle,
    string CollectionName,
    IReadOnlyList<Guid> MemberIds);
