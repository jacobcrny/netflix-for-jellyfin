namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure lifecycle planner over the <see cref="ProvenanceRegistry"/>: given the
/// registry, the configured Categories, the existing collections, and the current
/// Seed plans, it assigns every managed collection one of five outcomes —
/// <see cref="ManagedCollectionOutcome.Keep"/>, <see cref="ManagedCollectionOutcome.Delete"/>,
/// <see cref="ManagedCollectionOutcome.RenameAdopt"/>, <see cref="ManagedCollectionOutcome.Adopt"/>,
/// or <see cref="ManagedCollectionOutcome.Create"/>. Its signatures contain no
/// Jellyfin types.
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
/// all: no migration adopt, no fresh Create — until it is re-enabled. A
/// registered Recommendation Collection whose Seed item was deleted from the
/// library (its SeedId is absent from the current library snapshot) is also
/// Keep with Freeze intent — there is no Seed left to recompute members from. Only
/// removed Categories and (when Recommendation Collections are enabled) Seeds
/// aged out of the current plan — item still in the library, simply not
/// selected — produce Delete.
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
/// Recommendation Collections have no 1.2.1 legacy, so they are never adopted or
/// renamed — only kept, created, or deleted. A Seed whose plan has zero matching
/// candidates yields no Create plan (empty-Seed suppression, issue #16 / ADR 0001):
/// absence from the registry is the suppressed state, and the ordinary Create path
/// runs on a later run once a matching candidate appears. When the feature is
/// disabled, Seed sources are out of scope entirely: registered Recommendation
/// Collections are left untouched (no Keep, Delete, or Create plans for them).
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
    /// <param name="seedPlans">The current Recommendation Collection plans from the <see cref="RecommendationPlanner"/> (the Seed state). A Seed plan with zero members yields no plan unless its collection is already registered — empty-Seed suppression (issue #16, ADR 0001).</param>
    /// <param name="recommendationsEnabled">Whether Recommendation Collections are enabled; when false, Seed sources are out of scope.</param>
    /// <param name="libraryItemIds">The ids of the items in the current library snapshot. Lets phase 3a split the fate of an unclaimed Seed: an id still in the library has simply aged out of the plan (Delete); an id absent from the library means the Seed item was deleted, so its collection is kept frozen.</param>
    /// <returns>One plan per managed collection: Categories in configuration order, then Seed plans, then orphaned-collection deletions.</returns>
    public static IReadOnlyList<ManagedCollectionPlan> Plan(
        ProvenanceRegistry registry,
        IReadOnlyList<CategorySnapshot> categories,
        IReadOnlyCollection<CollectionSnapshot> existingCollections,
        IReadOnlyList<RecommendationCollectionPlan> seedPlans,
        bool recommendationsEnabled,
        IReadOnlyCollection<Guid> libraryItemIds)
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

        if (recommendationsEnabled)
        {
            // Phase 2: Recommendation Collections for the current Seeds. Never
            // adopted or renamed — no 1.2.1 legacy exists for them.
            foreach (var seedPlan in seedPlans)
            {
                var source = new ProvenanceSource(ProvenanceSourceKind.Seed, seedPlan.SeedTitle, seedPlan.SeedId, seedPlan.ProviderId);
                var registered = FindRegisteredSeed(registry, existingCollections, claimed, seedPlan.SeedId);
                if (registered is not null)
                {
                    // Suppression is a creation-time decision only. Under the
                    // quality-ranked Seed selection (issue #30) a Seed plan
                    // always carries at least one member, so the empty-
                    // registration scenario no longer reaches this branch from
                    // the recommendation planner: a Seed that loses all its
                    // Qualifying Results leaves the plan and its registered
                    // collection is Deleted via phase 3a (self-heal — ADR
                    // 0001's keep-when-empty non-goal is vacated; recorded in
                    // spec #30). The Seed is in the current plan, so the Keep
                    // means sync.
                    claimed.Add(registered.Id);
                    plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.Keep, registered.Id, seedPlan.CollectionName, source, ManagedCollectionKeepIntent.Sync));
                    continue;
                }

                if (seedPlan.MemberIds.Count == 0)
                {
                    // Empty-Seed suppression (issue #16, ADR 0001): a Seed with no
                    // matching unwatched candidates yields no Create plan. An empty
                    // BoxSet would register an entry Jellyfin hides from every
                    // hierarchy view and run the external poster chain for a
                    // collection nobody can see. Absence from the registry IS the
                    // suppressed state: the next run re-plans the Seed the moment a
                    // matching candidate appears, through the ordinary Create path.
                    continue;
                }

                plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.Create, null, seedPlan.CollectionName, source));
            }

            // Phase 3a: registered Recommendation Collections whose Seed is no
            // longer in the plan split on the library snapshot:
            //   - the Seed item is still in the library but was not selected:
            //     the Seed aged out of the lookback window, has no Qualifying
            //     Results, or was pushed out of the top Seed count — an
            //     Orphaned Collection, Delete;
            //   - the Seed item is absent from the library: the item was deleted,
            //     so the collection is KEPT, frozen — there is no Seed left to
            //     recompute members from, mirroring the Disabled-Category freeze;
            //   - both the Seed and its collection are gone: nothing to freeze, so
            //     the Delete outcome surfaces to drop the stale registry entry.
            var liveItemIds = new HashSet<Guid>(libraryItemIds);
            var existingCollectionIds = existingCollections.Select(collection => collection.Id).ToHashSet();
            foreach (var (collectionId, source) in registry.Entries)
            {
                if (claimed.Contains(collectionId) || source.Kind != ProvenanceSourceKind.Seed)
                {
                    continue;
                }

                var collectionExists = existingCollectionIds.Contains(collectionId);
                if (collectionExists && source.SeedId is { } seedId && liveItemIds.Contains(seedId))
                {
                    plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.Delete, collectionId, source.CollectionName, source));
                    continue;
                }

                if (collectionExists)
                {
                    // Frozen, and the plan says so: the Seed item was deleted, so
                    // there is no Seed left to recompute members from.
                    plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.Keep, collectionId, source.CollectionName, source, ManagedCollectionKeepIntent.Freeze));
                    continue;
                }

                plans.Add(new ManagedCollectionPlan(ManagedCollectionOutcome.Delete, collectionId, source.CollectionName, source));
            }
        }

        // Phase 3b: registered Category Collections whose Category no longer exists
        // in configuration are Orphaned Collections. A Disabled Category still
        // exists, so its collection is never a cleanup candidate.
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

    /// <summary>
    /// Finds the registered Recommendation Collection for a Seed, preferring an
    /// entry whose collection still exists. Entries already claimed by another
    /// plan are skipped.
    /// </summary>
    private static CollectionSnapshot? FindRegisteredSeed(
        ProvenanceRegistry registry,
        IReadOnlyCollection<CollectionSnapshot> existingCollections,
        HashSet<Guid> claimed,
        Guid seedId)
    {
        return registry.Entries
            .Where(entry => !claimed.Contains(entry.Key)
                && entry.Value.Kind == ProvenanceSourceKind.Seed
                && entry.Value.SeedId == seedId)
            .Select(entry => existingCollections.FirstOrDefault(collection => collection.Id == entry.Key))
            .FirstOrDefault(collection => collection is not null);
    }
}
