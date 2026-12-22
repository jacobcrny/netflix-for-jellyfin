namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure lifecycle planner over the <see cref="ProvenanceRegistry"/>: given the
/// registry, the configured Categories, and the existing collections, it
/// assigns every managed collection one of five outcomes —
/// <see cref="ManagedCollectionOutcome.Keep"/>, <see cref="ManagedCollectionOutcome.Delete"/>,
/// <see cref="ManagedCollectionOutcome.RenameAdopt"/>, <see cref="ManagedCollectionOutcome.Adopt"/>,
/// or <see cref="ManagedCollectionOutcome.Create"/>. It also plans the legacy
/// migration (<see cref="PlanLegacyMigration"/>): the Seed-sourced household
/// Recommendation Collections the registry still owns. Its signatures contain
/// no Jellyfin types.
/// </summary>
/// <remarks>
/// <para>
/// The registry is the only ownership mechanism. Unregistered collections are
/// hand-made: they are never adopted, renamed, or touched — except during the
/// first-run migration window (an empty registry, which is also what a missing or
/// corrupt state file loads as), where the legacy migration rule applies for an
/// enabled Category: a collection named exactly "{Category}" is adopted; else one
/// named "Netflix - {Category}" is renamed to drop the prefix, then adopted; else
/// a fresh collection is created. The migration rules are idempotent, so a lost
/// registry re-migrates safely.
/// </para>
/// <para>
/// Frozen semantics are honored and stated, never re-derived at execution: a
/// Disabled Category is skipped unless its registered collection exists, in which
/// case it is Keep with <see cref="ManagedCollectionKeepIntent.Freeze"/> — never a
/// cleanup candidate. A Disabled Category without a collection gets no plan at
/// all: no migration adopt, no fresh Create — until it is re-enabled. Only removed
/// Categories produce Delete.
/// Delete is planning only: whether the adapter executes the deletion is decided
/// by the global orphan-cleanup toggle (ticket #11), not by the planner.
/// </para>
/// <para>
/// The plans carry the whole lifecycle truth. A Keep plan states its meaning via
/// <see cref="ManagedCollectionPlan.KeepIntent"/> (sync or freeze), and a plan
/// that directs membership computation — a Category Create or a sync Keep —
/// carries the Category's rule stamped from its <see cref="CategorySnapshot"/>.
/// The adapter executes the plans; it re-derives nothing. An enabled Category
/// whose snapshot carries no rule breaks that invariant and fails fast here,
/// at the seam, with an exception naming the Category.
/// </para>
/// <para>
/// The planner is Categories-only (ticket #39): Recommendation Collections moved
/// to per-user Recommendation Playlists, planned and reconciled by
/// <see cref="RecommendationPlanner"/> and <see cref="PlaylistReconciliationPlanner"/>.
/// Registered Seed-sourced collections — legacy household artifacts — get no
/// lifecycle plan of any kind: no Keep, no Delete, no Create.
/// <see cref="PlanLegacyMigration"/> plans their removal (ticket #40), and the
/// adapter applies it.
/// </para>
/// </remarks>
public static class ManagedCollectionPlanner
{
    /// <summary>
    /// The 1.2.1-era collection name prefix ("Netflix - ") used by the first-run
    /// migration rule. New collections are never prefixed.
    /// </summary>
    public const string LegacyCollectionPrefix = "Netflix - ";

    /// <summary>
    /// Plans the lifecycle of every managed collection for one run.
    /// </summary>
    /// <param name="registry">The provenance registry; an empty registry opens the first-run migration window.</param>
    /// <param name="categories">Snapshots of the configured Categories, in configuration order. An enabled Category must carry its <see cref="CategoryRule"/>: a plan that directs membership computation (a Category Create or a sync Keep) fails fast when the rule is missing. A disabled Category may carry none — it computes no membership.</param>
    /// <param name="existingCollections">Snapshots of the collections that currently exist in the library.</param>
    /// <returns>One plan per managed collection: Categories in configuration order, then orphaned-collection deletions.</returns>
    public static IReadOnlyList<ManagedCollectionPlan> Plan(
        ProvenanceRegistry registry,
        IReadOnlyList<CategorySnapshot> categories,
        IReadOnlyCollection<CollectionSnapshot> existingCollections)
    {
        var plans = new List<ManagedCollectionPlan>();
        var claimed = new HashSet<Guid>();
        var isFirstRun = registry.IsEmpty;

        // Phase 1: Categories, in configuration order.
        foreach (var category in categories)
        {
            if (string.IsNullOrWhiteSpace(category.Name))
            {
                continue;
            }

            var name = category.Name.Trim();
            var source = new ProvenanceSource(ProvenanceSourceKind.Category, name);

            var registered = FindRegisteredCategory(registry, existingCollections, claimed, name);
            if (registered is not null)
            {
                // Registered and its collection exists: keep. This covers Disabled
                // Categories too — frozen, never a cleanup candidate. The plan
                // states the meaning: an enabled Category syncs, a Disabled one
                // freezes (issue #26 — the adapter executes, it does not re-derive).
                claimed.Add(registered.Id);
                var intent = category.Enabled ? ManagedCollectionKeepIntent.Sync : ManagedCollectionKeepIntent.Freeze;
                // The rule rides only the sync keep: a frozen collection is never
                // synchronized, so it computes no membership. A sync keep directs
                // membership, so it must carry the rule — an enabled Category
                // without one fails fast here, at the seam.
                var rule = category.Enabled ? RequireMembershipRule(category, name) : null;
                plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.Keep, registered.Id, source.CollectionName, source, intent, rule));
                continue;
            }

            if (!category.Enabled)
            {
                // Disabled Category without a collection: no plan at all. Skipped
                // before the migration rules and the fresh-Create path, so it never
                // adopts, never rename-adopts, and never gets created — it only
                // enters the build lifecycle once re-enabled.
                continue;
            }

            if (isFirstRun)
            {
                // First-run migration: adopt an exact-name collection, else rename-
                // adopt the legacy prefixed one. Hand-made collections that match
                // neither rule are never touched.
                var exact = existingCollections.FirstOrDefault(collection =>
                    !claimed.Contains(collection.Id)
                    && string.Equals(collection.Name, name, StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                {
                    claimed.Add(exact.Id);
                    plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.Adopt, exact.Id, source.CollectionName, source));
                    continue;
                }

                var legacyName = LegacyCollectionPrefix + name;
                var legacy = existingCollections.FirstOrDefault(collection =>
                    !claimed.Contains(collection.Id)
                    && string.Equals(collection.Name, legacyName, StringComparison.OrdinalIgnoreCase));
                if (legacy is not null)
                {
                    claimed.Add(legacy.Id);
                    plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.RenameAdopt, legacy.Id, source.CollectionName, source));
                    continue;
                }
            }

            // Enabled Category with no collection to adopt (or a stale registration
            // whose collection is gone): create fresh. The Create plan carries the
            // Category's rule — creating resolves the source's current membership —
            // and a missing rule fails fast here, at the seam.
            plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.Create, null, source.CollectionName, source, null, RequireMembershipRule(category, name)));
        }

        // Phase 2: registered Category Collections whose Category no longer exists
        // in configuration are Orphaned Collections. A Disabled Category still
        // exists, so its collection is never a cleanup candidate. Registered
        // Seed-sourced collections are never planned here: a user-less entry
        // is a legacy household artifact PlanLegacyMigration removes, and a
        // user-owned entry is a Recommendation Collection the recommendation
        // writer reconciles (ticket #49) — neither is this planner's business.
        foreach (var (collectionId, source) in registry.Entries)
        {
            if (claimed.Contains(collectionId) || source.Kind != ProvenanceSourceKind.Category)
            {
                continue;
            }

            if (CategoryEligibility.IsCleanupCandidate(categories, source.Name))
            {
                plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.Delete, collectionId, source.CollectionName, source));
            }
        }

        return plans;
    }

    /// <summary>
    /// Plans the legacy migration (ticket #40, ADR 0002): the Seed-sourced
    /// household Recommendation Collections the run deletes. The registry is
    /// the sole ownership proof — every <see cref="ProvenanceRegistry.Entries"/>
    /// entry with a <see cref="ProvenanceSourceKind.Seed"/> source and NO owning
    /// user's id is a legacy household Recommendation Collection (ticket #49:
    /// an entry carrying a user's id is a user-owned Recommendation Collection —
    /// a BoxSet this build owns — and is never a migration target; Recommendation
    /// Playlist entries live in <see cref="ProvenanceRegistry.Playlists"/> and
    /// are never migration targets either), and unregistered
    /// collections are hand-made: never targeted, whatever their name. An
    /// empty registry — which is also what a missing or corrupt state file
    /// loads as — plans zero deletions: a lost registry leaves old household
    /// collections untouched forever. The migration runs every run, ungated
    /// by version and by the orphan-cleanup toggle, and is idempotent: once
    /// the deletions are applied, re-planning plans nothing.
    /// </summary>
    /// <param name="registry">The provenance registry; only its user-less Seed-sourced collection entries are migration targets.</param>
    /// <returns>One deletion per registered user-less Seed-sourced entry, ordered by collection id so repeated runs are stable.</returns>
    public static IReadOnlyList<LegacyCollectionDeletion> PlanLegacyMigration(ProvenanceRegistry registry)
    {
        return registry.Entries
            .Where(entry => entry.Value.Kind == ProvenanceSourceKind.Seed && entry.Value.UserId is null)
            .OrderBy(entry => entry.Key)
            .Select(entry => new LegacyCollectionDeletion(entry.Key, entry.Value))
            .ToList();
    }

    /// <summary>
    /// The rule-stamping invariant, enforced where the planner stamps a rule onto
    /// a plan that directs membership computation (a Category Create or a sync
    /// Keep): the plan must carry the Category's rule, because the adapter
    /// computes membership from the stamped rule and never re-derives the
    /// Category. An enabled <see cref="CategorySnapshot"/> with no rule breaks
    /// that invariant — throw here, where the failure can name the Category,
    /// instead of letting a null-rule dereference surface deep in adapter
    /// execution. Disabled Categories never reach this helper: a frozen Keep
    /// computes no membership and legitimately carries no rule.
    /// </summary>
    private static CategoryRule RequireMembershipRule(CategorySnapshot category, string categoryName) =>
        category.Rule ?? throw new ArgumentException(
            $"Category \"{categoryName}\" is enabled but carries no rule: a plan that directs membership computation (a Category Create or a sync Keep) must carry the Category's rule.");

    /// <summary>
    /// Finds the registered Category source for a Category name, preferring an
    /// entry whose collection still exists (a stale entry — registered, collection
    /// gone — yields no match, so the planner plans a fresh Create and the stale
    /// entry is pruned). Entries already claimed by another plan are skipped.
    /// </summary>
    private static CollectionSnapshot? FindRegisteredCategory(
        ProvenanceRegistry registry,
        IReadOnlyCollection<CollectionSnapshot> existingCollections,
        HashSet<Guid> claimed,
        string categoryName)
    {
        return registry.Entries
            .Where(entry => !claimed.Contains(entry.Key)
                && entry.Value.Kind == ProvenanceSourceKind.Category
                && string.Equals(entry.Value.Name, categoryName, StringComparison.OrdinalIgnoreCase))
            .Select(entry => existingCollections.FirstOrDefault(collection => collection.Id == entry.Key))
            .FirstOrDefault(collection => collection is not null);
    }
}
