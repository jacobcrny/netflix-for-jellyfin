namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// One planned lifecycle action for a managed collection, as produced by the
/// <see cref="ManagedCollectionPlanner"/>. The plan is pure data — applying it
/// (renaming, adopting, creating, synchronizing, and deleting) is the
/// adapter's job, and the plan carries the whole lifecycle truth: a Keep plan
/// states whether it means sync or freeze, and a plan that directs membership
/// computation carries the rules to compute it with.
/// </summary>
/// <param name="Outcome">The lifecycle outcome for this collection.</param>
/// <param name="CollectionId">The target collection's id for Keep, Delete, RenameAdopt, and Adopt; null for Create.</param>
/// <param name="CollectionName">The name the collection should carry: the Category name for category sources, or "Because You Watched {Seed}" for Recommendation Collections. For RenameAdopt this is the post-rename target name.</param>
/// <param name="Source">The provenance to record for the collection (Keep keeps the registered source; the others register this source).</param>
/// <param name="KeepIntent">What a Keep plan means — <see cref="ManagedCollectionKeepIntent.Sync"/> or <see cref="ManagedCollectionKeepIntent.Freeze"/>. Non-null exactly when <paramref name="Outcome"/> is Keep; null for every other outcome.</param>
/// <param name="Rule">The Category's rules, stamped from the matched <see cref="CategorySnapshot"/>. Non-null exactly when the plan directs membership computation — a Category Create or a Keep with <see cref="ManagedCollectionKeepIntent.Sync"/> intent; null for Seed sources, frozen Keeps, and the migration adoptions, which never compute membership.</param>
public sealed record ManagedCollectionPlan(
    ManagedCollectionOutcome Outcome,
    Guid? CollectionId,
    string CollectionName,
    CollectionSource Source,
    ManagedCollectionKeepIntent? KeepIntent = null,
    CategoryRule? Rule = null);
