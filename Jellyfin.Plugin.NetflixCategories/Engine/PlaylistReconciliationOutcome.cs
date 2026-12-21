namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The reconciliation action the <see cref="PlaylistReconciliationPlanner"/>
/// assigns to one Recommendation Playlist for a run.
/// </summary>
public enum PlaylistReconciliationOutcome
{
    /// <summary>
    /// Owned, and its playlist already matches the current plan exactly — same
    /// name, same ranked members: no action. Hand-edits to owned playlists do
    /// not stick; they surface as an Update on the next run.
    /// </summary>
    Keep,

    /// <summary>
    /// The plan wants a playlist no registered artifact fulfills: nothing is
    /// owned for the plan's (user, seed) key, or the registered entry carries
    /// no artifact id, or the registered artifact no longer exists. Create a
    /// fresh playlist and register it under (user, seed) with its artifact id.
    /// </summary>
    Create,

    /// <summary>
    /// Owned, but the playlist's name or members differ from the plan: replace
    /// both with the plan's — name and ranked member ids wholesale.
    /// </summary>
    Update,

    /// <summary>
    /// Registered, but the (user, seed) key is no longer in the plan — the
    /// Seed aged out, the user disappeared, or the playlist artifact is gone
    /// and the entry is stale. Delete the playlist immediately — no freeze, no
    /// orphan-cleanup-toggle gating — and drop the registry entry so it is
    /// pruned.
    /// </summary>
    Delete,
}
