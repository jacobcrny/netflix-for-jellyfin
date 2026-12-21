namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// One planned reconciliation action for a Recommendation Playlist, as produced
/// by the <see cref="PlaylistReconciliationPlanner"/>. The plan is pure data —
/// creating, updating, or deleting the playlist is the adapter's job, and the
/// plan carries the whole lifecycle truth: the adapter executes the plans and
/// re-derives nothing.
/// </summary>
/// <param name="Outcome">The reconciliation action for this playlist.</param>
/// <param name="PlaylistId">The playlist artifact's id for Keep, Update, and Delete; null for Create (the adapter registers the artifact id once the playlist exists) and for a Delete whose registry entry carried no artifact id (nothing to delete — the entry is pruned).</param>
/// <param name="UserId">The owning user's id: the plan entry's for a planned action, the registry key's for an aged-out Delete.</param>
/// <param name="SeedId">The id of the Seed item grounding the playlist, per the plan entry or the registry key.</param>
/// <param name="PlaylistName">The name the playlist should carry: the plan's name for a planned action, or the registered name ("Because You Watched {Seed}") for a Delete, kept for the deletion log.</param>
/// <param name="MemberIds">The ranked member ids the playlist should carry — the plan's members for Create, Update, and Keep; empty for Delete.</param>
/// <param name="Source">The provenance to record for the playlist: the registered source for Keep, Update, and Delete (ownership is unchanged); a fresh (user, seed, Seed) source with a null artifact id for Create, which the adapter stamps once the playlist exists.</param>
public sealed record PlaylistReconciliationPlan(
    PlaylistReconciliationOutcome Outcome,
    Guid? PlaylistId,
    Guid UserId,
    Guid SeedId,
    string PlaylistName,
    IReadOnlyList<Guid> MemberIds,
    ProvenanceSource Source);
