namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The lifecycle outcome the <see cref="ManagedCollectionPlanner"/> assigns to one
/// managed collection for a run.
/// </summary>
public enum ManagedCollectionOutcome
{
    /// <summary>
    /// Registered, and its source still exists: keep the collection. The plan's
    /// <see cref="ManagedCollectionPlan.KeepIntent"/> states what the keep means:
    /// Sync aligns membership with an active source (an enabled Category, or a
    /// Seed present in the current plan); Freeze keeps a Disabled Category's
    /// collection or a Recommendation Collection whose Seed item was deleted from
    /// the library as-is — never synced, never cleaned up.
    /// </summary>
    Keep,

    /// <summary>
    /// Registered, but its source is gone (the Category was removed from
    /// configuration, or the Seed item is still in the library but aged out of the
    /// current plan): an Orphaned Collection. Also surfaces for a registry entry
    /// whose collection no longer exists, so the stale entry is dropped. Planning
    /// only — whether the adapter executes the cleanup is decided by the global
    /// orphan-cleanup toggle (ticket #11); when it is off, the collection is kept
    /// and only logged.
    /// </summary>
    Delete,

    /// <summary>
    /// First-run migration: an unregistered collection named "Netflix - {Category}"
    /// is renamed to "{Category}" (membership and manual tweaks preserved), then
    /// adopted and registered.
    /// </summary>
    RenameAdopt,

    /// <summary>
    /// First-run migration: an unregistered collection named exactly "{Category}"
    /// is adopted and registered as-is.
    /// </summary>
    Adopt,

    /// <summary>
    /// No collection exists for the source (or the registered collection is gone):
    /// create a fresh collection and register it.
    /// </summary>
    Create,
}
