namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// One out-of-plan Recommendation Collection for the ticket #50 cleanup to
/// delete: a registry-proven, user-owned entry whose (user, seed) fell out of
/// the current plan — a genre-deduplication loser, or a gone Seed with no
/// frozen-gone semantics — as planned by
/// <see cref="PlaylistReconciliationPlanner.PlanCollectionCleanup"/>. The plan
/// is pure data — applying it (deleting the collection and dropping its
/// registry entry) is the adapter's job.
/// </summary>
/// <param name="CollectionId">The id of the collection to delete and of the registry entry to drop.</param>
/// <param name="Source">The registered Seed-sourced provenance the collection derives from; carries the display name for the deletion log.</param>
public sealed record RecommendationCleanupDeletion(Guid CollectionId, ProvenanceSource Source);