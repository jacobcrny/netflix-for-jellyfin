namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure planner for the registered artifacts the current design no longer
/// plans: given the <see cref="ProvenanceRegistry"/> and the current per-user
/// plans from the <see cref="RecommendationPlanner"/>, it plans the deletions
/// of the superseded artifacts (ticket #50, ADR 0004) —
/// <see cref="PlanPlaylistMigration"/> deletes every registered playlist-era
/// Recommendation Playlist (superseded by Recommendation Collections), and
/// <see cref="PlanCollectionCleanup"/> deletes the registered user-owned
/// Recommendation Collections that fell out of the current plan. Its
/// signatures contain no Jellyfin types.
/// </summary>
/// <remarks>
/// <para>
/// The registry is the only ownership mechanism: hand-made playlists and
/// collections are invisible to both planners by construction and never
/// appear in any deletion, whatever their name or members. The registry is
/// also the only ownership the deletions need — an artifact outside the
/// registry is hand-made and is never touched, and an entry recorded without
/// an artifact id is dropped from the registry without any name matching.
/// </para>
/// <para>
/// Ordering is deterministic so repeated runs are stable: playlist migrations
/// come in (user, seed) key order, collection cleanups in collection-id
/// order, whatever order the registry enumerates in.
/// </para>
/// </remarks>
public static class SupersededArtifactPlanner
{
    /// <summary>
    /// Plans the playlist-era migration (ticket #50, ADR 0004): the
    /// Recommendation Playlists this run deletes. Every entry of
    /// <see cref="ProvenanceRegistry.Playlists"/> is a playlist-era
    /// Recommendation Playlist the plugin owns — the registry is the sole
    /// ownership proof, so hand-made playlists are invisible by construction,
    /// whatever their name or members. Playlists are superseded by
    /// Recommendation Collections, so the migration runs every run, ungated,
    /// and is idempotent: once the deletions are applied the map is empty and
    /// re-planning plans nothing. Entries recorded before artifact ids existed
    /// carry a null playlist id — there is no artifact to delete, and the
    /// adapter drops the entry only.
    /// </summary>
    /// <param name="registry">The provenance registry; every entry of its Playlists map is a migration target.</param>
    /// <returns>One deletion per registered playlist entry, ordered by (user, seed) so repeated runs are stable.</returns>
    public static IReadOnlyList<PlaylistMigrationDeletion> PlanPlaylistMigration(ProvenanceRegistry registry)
    {
        return registry.Playlists
            .OrderBy(entry => entry.Key.UserId)
            .ThenBy(entry => entry.Key.SeedId)
            .Select(entry => new PlaylistMigrationDeletion(entry.Key, entry.Value.PlaylistId, entry.Value))
            .ToList();
    }

    /// <summary>
    /// Plans the out-of-plan Recommendation Collection cleanup (ticket #50):
    /// the user-owned Recommendation Collection BoxSets whose (user, seed) is
    /// not in the current plan — a genre-deduplication loser, or a gone Seed
    /// with no frozen-gone semantics. The registry is the sole ownership proof:
    /// only <see cref="ProvenanceRegistry.Entries"/> entries with a Seed
    /// source and an owning user are targeted, and only when their key is not
    /// planned — collections still in the plan belong to the #49 path,
    /// Category entries to the <see cref="ManagedCollectionPlanner"/>, and
    /// user-less Seed entries to
    /// <see cref="ManagedCollectionPlanner.PlanLegacyMigration"/>. Keys are
    /// (user, seed), not names: a renamed Seed still matches its key.
    /// </summary>
    /// <param name="registry">The provenance registry; only its user-owned Seed-sourced collection entries are candidates.</param>
    /// <param name="collectionPlans">The current Recommendation Collection plans from the <see cref="RecommendationPlanner"/>; their (user, seed) pairs are the planned set.</param>
    /// <returns>One deletion per registered out-of-plan collection, ordered by collection id so repeated runs are stable.</returns>
    public static IReadOnlyList<RecommendationCleanupDeletion> PlanCollectionCleanup(
        ProvenanceRegistry registry,
        IReadOnlyList<RecommendationCollectionPlan> collectionPlans)
    {
        var planned = new HashSet<PlaylistKey>(
            collectionPlans.Select(plan => new PlaylistKey(plan.UserId, plan.SeedId)));

        return registry.Entries
            .Where(entry => entry.Value.Kind == ProvenanceSourceKind.Seed
                && entry.Value.UserId is { } userId
                && (entry.Value.SeedId is null || !planned.Contains(new PlaylistKey(userId, entry.Value.SeedId.Value))))
            .OrderBy(entry => entry.Key)
            .Select(entry => new RecommendationCleanupDeletion(entry.Key, entry.Value))
            .ToList();
    }
}