namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// What a <see cref="ManagedCollectionOutcome.Keep"/> plan means for an existing
/// Managed Collection: whether its membership is synchronized with its source's
/// current state, or the collection is left frozen. The intent is stated by the
/// <see cref="ManagedCollectionPlanner"/> on every Keep plan, so the adapter
/// executes the decision instead of re-deriving it.
/// </summary>
public enum ManagedCollectionKeepIntent
{
    /// <summary>
    /// Sync: align the collection's membership with its source's current state —
    /// an enabled Category's current Matches, or a Seed present in the current
    /// Recommendation Collection plan — adding newly matching items and, when
    /// configured, removing Stale Items.
    /// </summary>
    Sync,

    /// <summary>
    /// Freeze: keep the collection as-is — never synchronized, never cleaned up.
    /// A Disabled Category's Managed Collection and a Recommendation Collection
    /// whose Seed item was deleted from the library are frozen: the former until
    /// the Category is re-enabled or removed, the latter because there is no Seed
    /// left to recompute members from.
    /// </summary>
    Freeze,
}
