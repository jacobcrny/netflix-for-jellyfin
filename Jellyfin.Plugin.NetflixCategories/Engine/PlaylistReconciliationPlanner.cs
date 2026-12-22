namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure reconciliation planner for Recommendation Playlists: given the
/// <see cref="ProvenanceRegistry"/>, the current per-user plans from the
/// <see cref="RecommendationPlanner"/>, and a snapshot of the plugin's owned
/// playlists as they exist, it assigns every owned/registered playlist and
/// every plan entry one action — <see cref="PlaylistReconciliationOutcome.Create"/>,
/// <see cref="PlaylistReconciliationOutcome.Update"/>,
/// <see cref="PlaylistReconciliationOutcome.Delete"/>, or
/// <see cref="PlaylistReconciliationOutcome.Keep"/> — so the owned playlists
/// match the current plan exactly. Its signatures contain no Jellyfin types.
/// </summary>
/// <remarks>
/// <para>
/// The registry is the only ownership mechanism, and it is the snapshot's
/// identity source: the caller projects registered entries onto the playlists
/// that exist, so unregistered (hand-made) playlists are outside the planner's
/// world by construction and never appear in any action. Registry keys are
/// (user, seed): the same title seeds different users' playlists
/// independently.
/// </para>
/// <para>
/// Full reconciliation, no freeze and no orphan-cleanup gating (ADR 0002): a
/// playlist whose Seed aged out of the plan is Deleted immediately, and a
/// registry entry whose playlist artifact no longer exists surfaces a Delete so
/// the stale entry is dropped from the registry. Hand-edits to owned playlists
/// do not stick — a name or member difference from the plan is an Update that
/// replaces both, and a snapshot whose members could not be determined is
/// treated as differing for the same reason.
/// </para>
/// <para>
/// Ordering is deterministic so repeated runs are stable: planned actions
/// follow the plan order the <see cref="RecommendationPlanner"/> produces, and
/// aged-out Deletes follow in (user, seed) key order.
/// </para>
/// </remarks>
public static class PlaylistReconciliationPlanner
{
    /// <summary>
    /// Plans the reconciliation of every owned Recommendation Playlist for one
    /// run.
    /// </summary>
    /// <param name="registry">The provenance registry; playlist entries key ownership on (user, seed). An empty registry owns nothing: every plan entry is a Create.</param>
    /// <param name="playlistPlans">The current per-user plans from the <see cref="RecommendationPlanner"/>. A plan entry whose (user, seed) is not registered is a Create; one that is registered is reconciled against the snapshot.</param>
    /// <param name="ownedPlaylists">A snapshot of the owned playlists as they exist — the registry projected onto the playlists that exist. Entries the registry does not own are ignored, never acted on.</param>
    /// <returns>One action per plan entry and per owned/registered playlist: planned actions in plan order, then aged-out Deletes in (user, seed) key order.</returns>
    public static IReadOnlyList<PlaylistReconciliationPlan> Plan(
        ProvenanceRegistry registry,
        IReadOnlyList<RecommendationCollectionPlan> playlistPlans,
        IReadOnlyCollection<OwnedPlaylistSnapshot> ownedPlaylists)
    {
        var actions = new List<PlaylistReconciliationPlan>();
        var planned = new HashSet<PlaylistKey>();

        // The snapshot is the registry projected onto the playlists that exist;
        // it is looked up by artifact id. A duplicate artifact id in the
        // snapshot is an input fault — the first occurrence wins.
        var ownedById = new Dictionary<Guid, OwnedPlaylistSnapshot>();
        foreach (var snapshot in ownedPlaylists)
        {
            ownedById.TryAdd(snapshot.PlaylistId, snapshot);
        }

        foreach (var playlistPlan in playlistPlans)
        {
            var key = new PlaylistKey(playlistPlan.UserId, playlistPlan.SeedId);
            planned.Add(key);
            if (!registry.Playlists.TryGetValue(key, out var source))
            {
                // Not owned: create. The registry is the only ownership
                // mechanism, so a same-named hand-made playlist is never
                // adopted or touched.
                actions.Add(PlanCreate(playlistPlan));
                continue;
            }

            if (source.PlaylistId is { } playlistId && ownedById.TryGetValue(playlistId, out var existing))
            {
                // Owned and present: the plan states Keep when the playlist
                // already matches the plan exactly — same name, same ranked
                // members in the same order — and Update otherwise. A name or
                // member difference replaces both wholesale, and a snapshot
                // whose members could not be determined counts as differing:
                // hand-edits to owned playlists do not stick (ADR 0002).
                var matchesPlan = existing.Name == playlistPlan.CollectionName
                    && existing.MemberIds is not null
                    && existing.MemberIds.SequenceEqual(playlistPlan.MemberIds);
                actions.Add(new PlaylistReconciliationPlan(
                    matchesPlan ? PlaylistReconciliationOutcome.Keep : PlaylistReconciliationOutcome.Update,
                    playlistId,
                    playlistPlan.UserId,
                    playlistPlan.SeedId,
                    playlistPlan.CollectionName,
                    playlistPlan.MemberIds,
                    source));
            }
            else
            {
                // Registered, but no artifact fulfills the plan entry: the
                // entry carries no artifact id, or the registered artifact no
                // longer exists. Create fresh — registering under (user,
                // seed) replaces the stale entry with the new artifact id.
                actions.Add(PlanCreate(playlistPlan));
            }
        }

        // Phase 2: registry entries whose (user, seed) left the plan — the
        // Seed aged out, the user disappeared, or the entry is stale because
        // its playlist artifact is gone. Delete immediately (no freeze, no
        // orphan-cleanup gating — ADR 0002), which also drops the stale entry
        // from the registry; an entry recorded without an artifact id carries
        // a null playlist id, so there is no artifact to delete. Sorted by
        // (user, seed) so repeated runs are stable whatever order the registry
        // enumerates in.
        foreach (var (key, source) in registry.Playlists.OrderBy(entry => entry.Key.UserId).ThenBy(entry => entry.Key.SeedId))
        {
            if (planned.Contains(key))
            {
                continue;
            }

            actions.Add(new PlaylistReconciliationPlan(
                PlaylistReconciliationOutcome.Delete,
                source.PlaylistId,
                key.UserId,
                key.SeedId,
                source.CollectionName,
                [],
                source));
        }

        return actions;
    }

    /// <summary>
    /// The Create action for a plan entry: a fresh (user, seed, Seed) source
    /// with a null artifact id, which the adapter stamps into the registry
    /// once the playlist exists.
    /// </summary>
    private static PlaylistReconciliationPlan PlanCreate(RecommendationCollectionPlan playlistPlan) =>
        new(
            PlaylistReconciliationOutcome.Create,
            null,
            playlistPlan.UserId,
            playlistPlan.SeedId,
            playlistPlan.CollectionName,
            playlistPlan.MemberIds,
            new ProvenanceSource(ProvenanceSourceKind.Seed, playlistPlan.SeedTitle, playlistPlan.SeedId, playlistPlan.UserId));
}
