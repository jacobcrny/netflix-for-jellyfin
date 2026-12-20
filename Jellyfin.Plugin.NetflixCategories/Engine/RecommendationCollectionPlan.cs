namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// One planned Recommendation Collection for a Seed: the collection to build and
/// its similarity-ranked, capped member ids. The plan is pure data — creating or
/// synchronizing the Managed Collection is the adapter's job. An item may appear
/// in multiple Seeds' plans; each collection is planned independently.
/// </summary>
/// <param name="SeedId">Id of the Seed item the collection is grounded in.</param>
/// <param name="SeedTitle">Display name of the Seed item; interpolated into the collection name.</param>
/// <param name="SeedLastPlayed">When the Seed was last played; the recency the collection is grounded in.</param>
/// <param name="CollectionName">The collection name to use: "Because You Watched {SeedTitle}", with no prefix.</param>
/// <param name="MemberIds">Ranked member item ids: similarity-ranked, excluding Watched items and all Seeds, capped at the configured maximum.</param>
public sealed record RecommendationCollectionPlan(
    Guid SeedId,
    string SeedTitle,
    DateTime SeedLastPlayed,
    string CollectionName,
    IReadOnlyList<Guid> MemberIds);
