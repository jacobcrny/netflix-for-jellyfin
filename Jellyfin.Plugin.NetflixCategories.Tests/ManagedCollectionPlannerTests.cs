using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the lifecycle planning seam: registry + configured
/// Categories + existing collections in, one five-outcome plan out.
/// Covers all five outcomes (keep, delete, rename-adopt, adopt, create), the
/// 1.2.1 migration rules (exact-name adopt, legacy rename-adopt, create fresh),
/// the frozen Disabled Category semantics, the Keep sync-vs-freeze intent,
/// rule stamping onto membership plans, registry-only ownership, the untouched
/// legacy Seed-sourced collections, and the hand-made collection safety
/// guarantees. Pure snapshots only — no Jellyfin types or mocks are involved.
/// </summary>
public class ManagedCollectionPlannerTests
{
    private static CategorySnapshot Category(string name, bool enabled = true, CategoryRule? rule = null) => new(name, enabled, rule);

    private static CategoryRule Rule(string genres = "Horror") => new(
        CategoryItemTypeFilter.Both, [genres], [], null, null, CategorySortOrder.CommunityRating, [], [], null, null);

    private static CollectionSnapshot Collection(string name, Guid? id = null) => new(id ?? Guid.NewGuid(), name);

    private static ProvenanceSource CategorySource(string name) => new(ProvenanceSourceKind.Category, name);

    private static ProvenanceSource SeedSource(string title, Guid seedId) => new(ProvenanceSourceKind.Seed, title, seedId);

    private static ProvenanceRegistry Registry(params (Guid CollectionId, ProvenanceSource Source)[] entries) =>
        new(entries.ToDictionary(entry => entry.CollectionId, entry => entry.Source));

    private static IReadOnlyList<ManagedCollectionPlan> Plan(
        ProvenanceRegistry registry,
        CategorySnapshot[] categories,
        CollectionSnapshot[] collections) =>
        ManagedCollectionPlanner.Plan(registry, categories, collections);

    // ---- Keep ----

    [Fact]
    public void Plan_KeepsARegisteredCategoryWhoseCollectionExists()
    {
        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));

        var plan = Plan(registry, [Category("Horror", rule: Rule())], [collection]).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(collection.Id, plan.CollectionId);
        Assert.Equal("Horror", plan.CollectionName);
        Assert.Equal(ProvenanceSourceKind.Category, plan.Source.Kind);
        Assert.Equal("Horror", plan.Source.Name);
    }

    [Fact]
    public void Plan_KeepsADisabledCategorysCollectionFrozen()
    {
        // A Disabled Category is frozen: its registered collection is kept, never
        // cleaned up.
        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));

        var plan = Plan(registry, [Category("Horror", enabled: false)], [collection]).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(collection.Id, plan.CollectionId);
    }

    [Fact]
    public void Plan_KeepsADisabledCategorysCollectionWhileCleaningUpOtherOrphanedCollections()
    {
        // Cleanup sweeps the whole registry in one pass, but a Disabled Category
        // still configured is frozen: its collection is kept even while other
        // Orphaned Collections in the same run are Delete candidates.
        var disabled = Collection("Horror");
        var orphan = Collection("Comedies");
        var registry = Registry(
            (disabled.Id, CategorySource("Horror")),
            (orphan.Id, CategorySource("Comedies")));

        var plan = Plan(registry, [Category("Horror", enabled: false), Category("Dramas", rule: Rule())], [disabled, orphan]);

        var keep = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Keep);
        Assert.Equal(disabled.Id, keep.CollectionId);

        var delete = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Delete);
        Assert.Equal(orphan.Id, delete.CollectionId);
        Assert.Equal("Comedies", delete.Source.Name);
    }

    [Fact]
    public void Plan_GivesNoPlanToRegisteredSeedSourcedCollections()
    {
        // The managed-collection planner is Categories-only (ticket #39): a
        // registered Seed-sourced collection — a legacy household Recommendation
        // Collection — gets no Keep, no Delete, no Create. It stays untouched on
        // disk until the migration (ticket #40) removes it.
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId)));

        var plan = Plan(registry, [], [collection]);

        Assert.Empty(plan);
    }

    // ---- Keep intent: sync vs freeze ----

    [Fact]
    public void Plan_KeepsMeanSyncForAnEnabledCategory()
    {
        // The Keep plan states its own meaning: an enabled Category's collection
        // is synchronized with the Category's current Matches.
        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));

        var plan = Plan(registry, [Category("Horror", rule: Rule())], [collection]).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(ManagedCollectionKeepIntent.Sync, plan.KeepIntent);
    }

    [Fact]
    public void Plan_KeepsMeanFreezeForADisabledCategory()
    {
        // A Disabled Category's collection is frozen: the plan says so, so the
        // adapter never re-derives the frozen state.
        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));

        var plan = Plan(registry, [Category("Horror", enabled: false)], [collection]).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(ManagedCollectionKeepIntent.Freeze, plan.KeepIntent);
    }

    [Fact]
    public void Plan_LeavesKeepIntentNullForNonKeepOutcomes()
    {
        // Sync-vs-freeze is a Keep concept: every other outcome carries no intent.
        var create = Plan(ProvenanceRegistry.Empty, [Category("Horror", rule: Rule())], []).Single();
        Assert.Null(create.KeepIntent);

        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));
        var delete = Plan(registry, [Category("New Releases", rule: Rule())], [collection]).Single(item => item.Outcome == ManagedCollectionOutcome.Delete);
        Assert.Null(delete.KeepIntent);
    }

    // ---- Disabled Category with no collection ----

    [Fact]
    public void Plan_PlansNothingForADisabledCategoryThatHasNoCollection()
    {
        // A Disabled Category is frozen and effectively invisible: with no
        // registered and no existing collection it gets no plan at all — no
        // fresh Create. It only enters the build lifecycle once re-enabled.
        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror", enabled: false)], []);

        Assert.Empty(plan);
    }

    [Fact]
    public void Plan_DoesNotAdoptAnExactNameCollectionForADisabledCategoryOnTheFirstRun()
    {
        // First-run migration window (empty registry): a Disabled Category is
        // skipped before the migration rules — the hand-made exact-name
        // collection stays unclaimed, and no Create plan is issued either.
        var exact = Collection("Horror");

        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror", enabled: false)], [exact]);

        Assert.DoesNotContain(plan, item => item.CollectionId == exact.Id);
        Assert.DoesNotContain(plan, item => item.Source.Name == "Horror");
    }

    [Fact]
    public void Plan_DoesNotRenameAdoptALegacyPrefixedCollectionForADisabledCategoryOnTheFirstRun()
    {
        // First-run migration window (empty registry): a Disabled Category does
        // not rename-adopt the "Netflix - {name}" legacy collection either —
        // it stays unclaimed until the Category is re-enabled.
        var legacy = Collection("Netflix - Horror");

        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror", enabled: false)], [legacy]);

        Assert.DoesNotContain(plan, item => item.CollectionId == legacy.Id);
        Assert.DoesNotContain(plan, item => item.Source.Name == "Horror");
    }

    [Fact]
    public void Plan_StillCreatesForEnabledCategoriesWhenADisabledOneIsSkipped()
    {
        // Skipping a collection-less Disabled Category does not disturb the rest
        // of the run: enabled Categories are still planned, in configuration order.
        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror", enabled: false), Category("Dramas", rule: Rule())], []);

        var dramas = Assert.Single(plan);
        Assert.Equal("Dramas", dramas.Source.Name);
        Assert.Equal(ManagedCollectionOutcome.Create, dramas.Outcome);
    }

    // ---- Delete ----

    [Fact]
    public void Plan_DeletesARegisteredCollectionWhoseCategoryWasRemoved()
    {
        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));

        var plan = Plan(registry, [Category("New Releases", rule: Rule())], [collection]);

        var delete = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Delete);
        Assert.Equal(collection.Id, delete.CollectionId);
        Assert.Equal("Horror", delete.Source.Name);
    }

    [Fact]
    public void Plan_DeletesARemovedCategorysCollectionEvenThoughDisabledCategoriesAreFrozen()
    {
        // Disabled applies to configured Categories only: a Category removed from
        // configuration has no Disabled state, so its registered collection is
        // always a cleanup candidate — a Disabled Category elsewhere in the
        // configuration does not protect it.
        var orphan = Collection("Horror");
        var registry = Registry((orphan.Id, CategorySource("Horror")));

        var plan = Plan(registry, [Category("Dramas", enabled: false)], [orphan]);

        var delete = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Delete);
        Assert.Equal(orphan.Id, delete.CollectionId);
        Assert.DoesNotContain(plan, item => item.Outcome == ManagedCollectionOutcome.Keep);
    }

    [Fact]
    public void Plan_DeletesARegisteredCollectionEvenWhenTheCategoryRemovalLeftTheCollectionGone()
    {
        // The collection is already gone; the Delete outcome still surfaces so the
        // registry entry can be dropped (ticket #11 executes the cleanup).
        var collectionId = Guid.NewGuid();
        var registry = Registry((collectionId, CategorySource("Horror")));

        var plan = Plan(registry, [Category("New Releases", rule: Rule())], []);

        var delete = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Delete);
        Assert.Equal(collectionId, delete.CollectionId);
    }

    // ---- RenameAdopt (first-run migration) ----

    [Fact]
    public void Plan_RenameAdoptsALegacyPrefixedCollectionOnTheFirstRun()
    {
        var legacy = Collection("Netflix - Horror");

        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror")], [legacy]).Single();

        Assert.Equal(ManagedCollectionOutcome.RenameAdopt, plan.Outcome);
        Assert.Equal(legacy.Id, plan.CollectionId);
        Assert.Equal("Horror", plan.CollectionName);
        Assert.Equal(ProvenanceSourceKind.Category, plan.Source.Kind);
        Assert.Equal("Horror", plan.Source.Name);
    }

    [Fact]
    public void Plan_DoesNotRenameAdoptOnceTheRegistryExists()
    {
        // After the migration window (registry non-empty), a leftover prefixed
        // collection looks hand-made: never renamed, never adopted, untouched.
        var registered = Collection("Dramas");
        var registry = Registry((registered.Id, CategorySource("Dramas")));
        var legacy = Collection("Netflix - Horror");

        var plan = Plan(registry, [Category("Dramas", rule: Rule()), Category("Horror", rule: Rule())], [registered, legacy]);

        Assert.DoesNotContain(plan, item => item.CollectionId == legacy.Id);
        var horror = Assert.Single(plan, item => item.Source.Name == "Horror");
        Assert.Equal(ManagedCollectionOutcome.Create, horror.Outcome);
    }

    // ---- Adopt (first-run migration) ----

    [Fact]
    public void Plan_AdoptsAnExactNameCollectionOnTheFirstRun()
    {
        var exact = Collection("Horror");

        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror")], [exact]).Single();

        Assert.Equal(ManagedCollectionOutcome.Adopt, plan.Outcome);
        Assert.Equal(exact.Id, plan.CollectionId);
        Assert.Equal("Horror", plan.CollectionName);
        Assert.Equal(ProvenanceSourceKind.Category, plan.Source.Kind);
    }

    [Fact]
    public void Plan_PrefersTheExactNameOverTheLegacyPrefixedCollection()
    {
        var exact = Collection("Horror");
        var legacy = Collection("Netflix - Horror");

        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror")], [legacy, exact]);

        var adopt = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Adopt);
        Assert.Equal(exact.Id, adopt.CollectionId);
        Assert.DoesNotContain(plan, item => item.CollectionId == legacy.Id);
    }

    [Fact]
    public void Plan_ReMigratesIdempotentlyWhenTheRegistryWasLost()
    {
        // A lost registry loads as empty: the first-run rules apply again. A
        // collection already renamed by an earlier partial run is adopt-by-exact-
        // name, never renamed a second time.
        var alreadyRenamed = Collection("Horror");

        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror")], [alreadyRenamed]).Single();

        Assert.Equal(ManagedCollectionOutcome.Adopt, plan.Outcome);
        Assert.Equal(alreadyRenamed.Id, plan.CollectionId);
    }

    // ---- Create ----

    [Fact]
    public void Plan_CreatesAFreshCollectionWhenNoneExists()
    {
        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror", rule: Rule())], []).Single();

        Assert.Equal(ManagedCollectionOutcome.Create, plan.Outcome);
        Assert.Null(plan.CollectionId);
        Assert.Equal("Horror", plan.CollectionName);
        Assert.Equal(CategorySource("Horror"), plan.Source);
    }

    [Fact]
    public void Plan_CreatesAFreshCollectionWhenTheRegisteredCollectionIsGone()
    {
        var registry = Registry((Guid.NewGuid(), CategorySource("Horror")));

        var plan = Plan(registry, [Category("Horror", rule: Rule())], []).Single();

        Assert.Equal(ManagedCollectionOutcome.Create, plan.Outcome);
        Assert.Null(plan.CollectionId);
    }

    // ---- Rule stamping: plans carry membership truth ----

    [Fact]
    public void Plan_CarriesTheCategoryRuleOntoMembershipPlans()
    {
        // Create and sync-Keep are the two plans that direct membership
        // computation; each carries the Category's rule, so the adapter computes
        // membership from the plan instead of re-deriving the Category by name
        // matching (issue #26).
        var rule = Rule();
        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));

        var keep = Plan(registry, [Category("Horror", rule: rule)], [collection]).Single();
        Assert.Equal(ManagedCollectionKeepIntent.Sync, keep.KeepIntent);
        Assert.Equal(rule, keep.Rule);

        var create = Plan(ProvenanceRegistry.Empty, [Category("Horror", rule: rule)], []).Single();
        Assert.Equal(ManagedCollectionOutcome.Create, create.Outcome);
        Assert.Equal(rule, create.Rule);
    }

    [Fact]
    public void Plan_CarriesNoRuleOntoPlansThatDoNotComputeMembership()
    {
        // Frozen Keeps, migration adoptions, and Deletes never compute
        // membership, so they carry no rule.
        var rule = Rule();
        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));

        var frozen = Plan(registry, [Category("Horror", enabled: false, rule: rule)], [collection]).Single();
        Assert.Equal(ManagedCollectionKeepIntent.Freeze, frozen.KeepIntent);
        Assert.Null(frozen.Rule);

        var legacy = Collection("Netflix - Drama");
        var renameAdopt = Plan(ProvenanceRegistry.Empty, [Category("Drama", rule: rule)], [legacy]).Single();
        Assert.Equal(ManagedCollectionOutcome.RenameAdopt, renameAdopt.Outcome);
        Assert.Null(renameAdopt.Rule);

        var exact = Collection("Drama");
        var adopt = Plan(ProvenanceRegistry.Empty, [Category("Drama", rule: rule)], [exact]).Single();
        Assert.Equal(ManagedCollectionOutcome.Adopt, adopt.Outcome);
        Assert.Null(adopt.Rule);

        var delete = Plan(registry, [Category("New Releases", rule: rule)], [collection]).Single(item => item.Outcome == ManagedCollectionOutcome.Delete);
        Assert.Null(delete.Rule);
    }

    [Fact]
    public void Plan_FailsFastWhenAnEnabledCategoryWithoutARuleWouldStampASyncKeep()
    {
        // A sync Keep directs membership computation, so it must carry the
        // Category's rule. An enabled Category snapshot with no rule breaks
        // the invariant: the planner fails fast at the seam, naming the
        // Category, instead of letting an NRE surface deep in adapter
        // execution.
        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));

        var ex = Assert.Throws<ArgumentException>(() => Plan(registry, [Category("Horror")], [collection]));

        Assert.Contains("Horror", ex.Message);
    }

    [Fact]
    public void Plan_FailsFastWhenAnEnabledCategoryWithoutARuleWouldStampACreate()
    {
        // A Create directs membership computation the same way: a rule-less
        // enabled Category fails fast at the seam, naming the Category.
        var ex = Assert.Throws<ArgumentException>(() => Plan(ProvenanceRegistry.Empty, [Category("Dramas")], []));

        Assert.Contains("Dramas", ex.Message);
    }

    // ---- Hand-made collection safety ----

    [Fact]
    public void Plan_NeverDeletesHandMadeCollectionsEvenWhenTheirNameMatchesARemovedCategory()
    {
        // Cleanup deletes only registry-registered collections: an unregistered
        // (hand-made) collection is never a Delete candidate — even when its name
        // matches a Category that was removed from configuration.
        var registered = Collection("Horror");
        var handMade = Collection("Horror");
        var registry = Registry((registered.Id, CategorySource("Horror")));

        var plan = Plan(registry, [Category("Dramas", rule: Rule())], [registered, handMade]);

        var delete = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Delete);
        Assert.Equal(registered.Id, delete.CollectionId);
        Assert.DoesNotContain(plan, item => item.CollectionId == handMade.Id);
    }

    [Fact]
    public void Plan_NeverTouchesHandMadeCollectionsOnTheFirstRun()
    {
        // A collection that matches neither migration rule is hand-made: never
        // adopted, renamed, or planned at all.
        var handMade = Collection("Family Movie Night");

        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror", rule: Rule())], [handMade]);

        Assert.DoesNotContain(plan, item => item.CollectionId == handMade.Id);
        var horror = Assert.Single(plan, item => item.Source.Name == "Horror");
        Assert.Equal(ManagedCollectionOutcome.Create, horror.Outcome);
    }

    [Fact]
    public void Plan_NeverAdoptsAnUnregisteredExactNameCollectionAfterTheMigrationWindow()
    {
        // After migration, an unregistered collection stays untouched even when
        // its name matches a Category: the registry is the only ownership path.
        var registered = Collection("Dramas");
        var registry = Registry((registered.Id, CategorySource("Dramas")));
        var handMade = Collection("Horror");

        var plan = Plan(registry, [Category("Dramas", rule: Rule()), Category("Horror", rule: Rule())], [registered, handMade]);

        Assert.DoesNotContain(plan, item => item.CollectionId == handMade.Id);
        var horror = Assert.Single(plan, item => item.Source.Name == "Horror");
        Assert.Equal(ManagedCollectionOutcome.Create, horror.Outcome);
    }

    // ---- Emptied configuration ----

    [Fact]
    public void Plan_TreatsAnEmptiedCategoryListAsNoCategories()
    {
        // The default catalog is not resurrected (issue #26): an emptied
        // configuration plans no Category collections, and the registered ones
        // are Orphaned Collections — cleanup executes per the global toggle.
        var collection = Collection("Horror");
        var registry = Registry((collection.Id, CategorySource("Horror")));

        var plan = Plan(registry, [], [collection]);

        var delete = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Delete);
        Assert.Equal(collection.Id, delete.CollectionId);
    }

    // ---- Ordering and claiming ----

    [Fact]
    public void Plan_ListsCategoryPlansInConfigurationOrder()
    {
        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror", rule: Rule()), Category("Dramas", rule: Rule()), Category("Comedies", rule: Rule())], []);

        Assert.Equal(["Horror", "Dramas", "Comedies"], plan.Select(item => item.Source.Name));
        Assert.All(plan, item => Assert.Equal(ManagedCollectionOutcome.Create, item.Outcome));
    }

    [Fact]
    public void Plan_SkipsUnnamedCategories()
    {
        var plan = Plan(ProvenanceRegistry.Empty, [Category(""), Category("  "), Category("Horror", rule: Rule())], []);

        var horror = Assert.Single(plan);
        Assert.Equal("Horror", horror.Source.Name);
    }

    [Fact]
    public void Plan_ClaimsEachCollectionOnceEvenWhenCategoriesShareAName()
    {
        var existing = Collection("Horror");

        var plan = Plan(ProvenanceRegistry.Empty, [Category("Horror", rule: Rule()), Category("Horror", rule: Rule())], [existing]);

        var adopt = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Adopt);
        Assert.Equal(existing.Id, adopt.CollectionId);
        Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Create);
        Assert.Equal(2, plan.Count);
    }

    // ---- Legacy migration (ticket #40) ----

    [Fact]
    public void PlanLegacyMigration_PlansDeletionsForEveryRegisteredSeedSourcedCollection()
    {
        // The registry is the sole ownership proof (ticket #40): every Seed-
        // sourced entry — a legacy household Recommendation Collection — is a
        // migration deletion, carrying the collection id and its source.
        var first = Collection("Because You Watched Severance");
        var second = Collection("Because You Watched Ted Lasso");
        var registry = Registry(
            (first.Id, SeedSource("Severance", Guid.NewGuid())),
            (second.Id, SeedSource("Ted Lasso", Guid.NewGuid())));

        var plan = ManagedCollectionPlanner.PlanLegacyMigration(registry);

        Assert.Equal(2, plan.Count);
        Assert.Contains(plan, deletion => deletion.CollectionId == first.Id);
        Assert.Contains(plan, deletion => deletion.CollectionId == second.Id);
        Assert.Equal("Severance", plan.Single(deletion => deletion.CollectionId == first.Id).Source.Name);
        Assert.Equal(ProvenanceSourceKind.Seed, plan.Single(deletion => deletion.CollectionId == first.Id).Source.Kind);
    }

    [Fact]
    public void PlanLegacyMigration_IgnoresCategorySourcedEntries()
    {
        // Only Seed-sourced entries are legacy household artifacts: registered
        // Category Collections stay under the lifecycle planner's Keep/Delete
        // rules, never the migration's.
        var category = Collection("Horror");
        var seed = Collection("Because You Watched Severance");
        var registry = Registry(
            (category.Id, CategorySource("Horror")),
            (seed.Id, SeedSource("Severance", Guid.NewGuid())));

        var plan = ManagedCollectionPlanner.PlanLegacyMigration(registry);

        var deletion = Assert.Single(plan);
        Assert.Equal(seed.Id, deletion.CollectionId);
        Assert.DoesNotContain(plan, item => item.CollectionId == category.Id);
    }

    [Fact]
    public void PlanLegacyMigration_NeverTargetsUserOwnedSeedCollections()
    {
        // A Seed-sourced collection entry carrying an owning user's id is a
        // Recommendation Collection (BoxSet) — the household-visible artifact
        // this build owns (ticket #49), not a legacy household artifact. The
        // migration targets only user-less Seed entries, so a live
        // Recommendation Collection is never deleted by the migration even
        // though it shares the Seed kind with legacy entries.
        var userId = Guid.NewGuid();
        var recommendation = Collection("Alice — Because You Watched Severance");
        var legacy = Collection("Because You Watched Severance");
        var registry = Registry(
            (recommendation.Id, new ProvenanceSource(ProvenanceSourceKind.Seed, "Alice — Because You Watched Severance", Guid.NewGuid(), userId)),
            (legacy.Id, SeedSource("Severance", Guid.NewGuid())));

        var plan = ManagedCollectionPlanner.PlanLegacyMigration(registry);

        var deletion = Assert.Single(plan);
        Assert.Equal(legacy.Id, deletion.CollectionId);
        Assert.DoesNotContain(plan, item => item.CollectionId == recommendation.Id);
    }

    [Fact]
    public void PlanLegacyMigration_DeletesNothingWhenTheRegistryIsEmpty()
    {
        // A lost or corrupt registry loads as empty: zero deletions are planned,
        // so old household collections stay untouched forever rather than being
        // guessed at (ticket #40).
        var plan = ManagedCollectionPlanner.PlanLegacyMigration(ProvenanceRegistry.Empty);

        Assert.Empty(plan);
    }

    [Fact]
    public void PlanLegacyMigration_NeverTargetsHandMadeCollections()
    {
        // The registry is the only ownership proof: a collection that looks
        // like a legacy household Recommendation Collection — named "Because
        // You Watched …" — but carries no registry entry is hand-made and is
        // never targeted, even when a registered collection shares its name.
        var registered = Collection("Because You Watched Severance");
        var handMade = Collection("Because You Watched Severance");
        var registry = Registry((registered.Id, SeedSource("Severance", Guid.NewGuid())));

        var plan = ManagedCollectionPlanner.PlanLegacyMigration(registry);

        var deletion = Assert.Single(plan);
        Assert.Equal(registered.Id, deletion.CollectionId);
        Assert.DoesNotContain(plan, item => item.CollectionId == handMade.Id);
    }

    [Fact]
    public void PlanLegacyMigration_PlansNothingOnceTheDeletionsAreApplied()
    {
        // The migration is idempotent (ticket #40): once the planned deletions
        // are applied — the collection gone and its registry entry dropped —
        // re-planning the updated registry plans nothing, so repeat runs are
        // safe.
        var first = Collection("Because You Watched Severance");
        var second = Collection("Because You Watched Ted Lasso");
        var registry = Registry(
            (first.Id, SeedSource("Severance", Guid.NewGuid())),
            (second.Id, SeedSource("Ted Lasso", Guid.NewGuid())));

        var plan = ManagedCollectionPlanner.PlanLegacyMigration(registry);
        var applied = plan
            .Aggregate(registry, (current, deletion) => current.Without(deletion.CollectionId));

        Assert.Equal(2, plan.Count);
        Assert.Empty(ManagedCollectionPlanner.PlanLegacyMigration(applied));
    }

    [Fact]
    public void PlanLegacyMigration_IsStableAcrossRepeatedRuns()
    {
        // The planner is clock-free and pure, and orders deletions by
        // collection id: identical registries produce identical plans, so
        // repeated runs are stable whatever order the registry enumerates in.
        var first = Collection("Because You Watched Severance");
        var second = Collection("Because You Watched Ted Lasso");
        var registry = Registry(
            (second.Id, SeedSource("Ted Lasso", Guid.NewGuid())),
            (first.Id, SeedSource("Severance", Guid.NewGuid())));

        var plan = ManagedCollectionPlanner.PlanLegacyMigration(registry);
        var repeated = ManagedCollectionPlanner.PlanLegacyMigration(registry);

        Assert.Equal(plan, repeated);
    }

    // ---- Determinism ----

    [Fact]
    public void Plan_IsStableAcrossRepeatedRuns()
    {
        // The planner is clock-free and pure (issue #26): identical inputs
        // produce identical plans. The time-sensitive decisions live at the
        // membership seam, where the adapter pins one "now" per run — this
        // seam never reads a clock.
        var rule = Rule();
        var kept = Collection("Horror");
        var frozen = Collection("Thriller");
        var orphaned = Collection("Drama");
        var registry = Registry(
            (kept.Id, CategorySource("Horror")),
            (frozen.Id, CategorySource("Thriller")),
            (orphaned.Id, CategorySource("Drama")));
        var categories = new[] { Category("Horror", rule: rule), Category("Thriller", enabled: false), Category("Comedy", rule: rule) };
        var collections = new[] { kept, frozen, orphaned };

        var first = Plan(registry, categories, collections);
        var second = Plan(registry, categories, collections);

        // The run spans the Category outcomes and both Keep intents, and repeats
        // exactly.
        Assert.Equal(4, first.Count);
        Assert.Contains(first, plan => plan.KeepIntent == ManagedCollectionKeepIntent.Sync);
        Assert.Contains(first, plan => plan.KeepIntent == ManagedCollectionKeepIntent.Freeze);
        Assert.Equal(first, second);
    }
}
