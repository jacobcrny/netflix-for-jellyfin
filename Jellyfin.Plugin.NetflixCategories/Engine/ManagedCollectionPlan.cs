namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// One planned lifecycle action for a managed collection, as produced by the
/// <see cref="ManagedCollectionPlanner"/>. The plan is pure data — applying it
/// (renaming, adopting, creating, synchronizing, and later deleting) is the
/// adapter's job.
/// </summary>
/// <param name="Outcome">The lifecycle outcome for this collection.</param>
/// <param name="CollectionId">The target collection's id for Keep, Delete, RenameAdopt, and Adopt; null for Create.</param>
/// <param name="CollectionName">The name the collection should carry: the Category name for category sources, or "Because You Watched {Seed}" for Recommendation Collections. For RenameAdopt this is the post-rename target name.</param>
/// <param name="Source">The provenance to record for the collection (Keep keeps the registered source; the others register this source).</param>
public sealed record ManagedCollectionPlan(
    ManagedCollectionOutcome Outcome,
    Guid? CollectionId,
    string CollectionName,
    CollectionSource Source);
