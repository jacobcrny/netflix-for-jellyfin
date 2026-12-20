using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the lifecycle planning seam: registry + configured
/// Categories + existing collections + Seed plans in, one five-outcome plan out.
/// Covers all five outcomes (keep, delete, rename-adopt, adopt, create), the
/// 1.2.1 migration rules (exact-name adopt, legacy rename-adopt, create fresh),
/// the frozen Disabled Category semantics, empty-Seed suppression, the Keep
/// sync-vs-freeze intent, rule stamping onto membership plans, registry-only
/// ownership, and the hand-made collection safety guarantees. Pure snapshots
/// only — no Jellyfin types or mocks are involved.
/// </summary>
public class ManagedCollectionPlannerTests
{
    private static CategorySnapshot Category(string name, bool enabled = true, CategoryRule? rule = null) => new(name, enabled, rule);

    private static CategoryRule Rule(string genres = "Horror") => new(
        CategoryItemTypeFilter.Both, [genres], [], null, null, CategorySortOrder.CommunityRating, [], [], null, null);

    private static CollectionSnapshot Collection(string name, Guid? id = null) => new(id ?? Guid.NewGuid(), name);

    private static CollectionSource CategorySource(string name) => new(CollectionSourceKind.Category, name);

    private static CollectionSource SeedSource(string title, Guid seedId, ProviderId? providerId = null) => new(CollectionSourceKind.Seed, title, seedId, providerId);

    private static ProvenanceRegistry Registry(params (Guid CollectionId, CollectionSource Source)[] entries) =>
        new(entries.ToDictionary(entry => entry.CollectionId, entry => entry.Source));

    /// <summary>
    /// A Seed plan carrying one ranked member by default: a Seed whose plan has
    /// zero members is the empty-Seed suppression case, so tests that exercise
    /// the ordinary Seed paths pass <c>memberIds: []</c> explicitly.
    /// </summary>
    private static RecommendationCollectionPlan SeedPlan(
        string seedTitle,
        Guid? seedId = null,
        ProviderId? providerId = null,
        Guid[]? memberIds = null)
    {
        var id = seedId ?? Guid.NewGuid();
        return new RecommendationCollectionPlan(id, seedTitle, $"Because You Watched {seedTitle}", memberIds ?? [Guid.NewGuid()], providerId);
    }

    private static IReadOnlyList<ManagedCollectionPlan> Plan(
        ProvenanceRegistry registry,
        CategorySnapshot[] categories,
        CollectionSnapshot[] collections,
        RecommendationCollectionPlan[]? seeds = null,
        bool recommendationsEnabled = true,
        Guid[]? libraryItemIds = null) =>
        ManagedCollectionPlanner.Plan(registry, categories, collections, seeds ?? [], recommendationsEnabled, libraryItemIds ?? []);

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
        Assert.Equal(CollectionSourceKind.Category, plan.Source.Kind);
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
    public void Plan_KeepsARegisteredSeedStillInCurrentPlan()
    {
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId)));
        var seedPlan = SeedPlan("Severance", seedId);

        var plan = Plan(registry, [], [collection], [seedPlan]).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(collection.Id, plan.CollectionId);
        Assert.Equal(CollectionSourceKind.Seed, plan.Source.Kind);
        Assert.Equal(seedId, plan.Source.SeedId);
    }

    [Fact]
    public void Plan_CarriesTheSeedPlansProviderIdIntoTheSeedSource()
    {
        // The provider id extracted by the RecommendationPlanner rides the plan
        // into the CollectionSource recorded for a created Recommendation Collection.
        var seedId = Guid.NewGuid();
        var seedPlan = SeedPlan("Severance", seedId, new ProviderId(ProviderKind.Tmdb, "329865"));

        var plan = Plan(ProvenanceRegistry.Empty, [], [], [seedPlan]).Single();

        Assert.Equal(ManagedCollectionOutcome.Create, plan.Outcome);
        Assert.Equal(new ProviderId(ProviderKind.Tmdb, "329865"), plan.Source.ProviderId);
    }

    [Fact]
    public void Plan_CarriesTheProviderIdOnAKeptSeedSource()
    {
        // Keep path: phase 2 rebuilds the source from the current plan, so the
        // provider id rides along for a still-active Seed too.
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId)));
        var seedPlan = SeedPlan("Severance", seedId, new ProviderId(ProviderKind.Imdb, "tt0111161"));

        var plan = Plan(registry, [], [collection], [seedPlan], libraryItemIds: [seedId]).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(new ProviderId(ProviderKind.Imdb, "tt0111161"), plan.Source.ProviderId);
    }

    [Fact]
    public void Plan_LeavesRegisteredSeedsEntirelyAloneWhenRecommendationsAreDisabled()
    {
        // Feature off: Seed sources are out of scope — no keep, no delete, no create.
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId)));

        var plan = Plan(registry, [], [collection], [SeedPlan("Severance", seedId)], recommendationsEnabled: false);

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
    public void Plan_KeepsMeanSyncForASeedStillInCurrentPlan()
    {
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId)));

        var plan = Plan(registry, [], [collection], [SeedPlan("Severance", seedId)]).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(ManagedCollectionKeepIntent.Sync, plan.KeepIntent);
    }

    [Fact]
    public void Plan_KeepsMeanFreezeForASeedGoneFromTheLibrary()
    {
        // The Seed item was deleted from the library: there is no Seed left to
        // recompute members from, so the Keep plan states the freeze.
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId)));

        var plan = Plan(registry, [], [collection], []).Single();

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

    [Fact]
    public void Plan_DeletesARegisteredSeedThatAgedOutOfTheCurrentPlan()
    {
        // Aged out: the Seed item is still in the library snapshot — it simply
        // was not selected this run — so its Recommendation Collection is a true
        // Orphaned Collection.
        var agedOutSeedId = Guid.NewGuid();
        var currentSeedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", agedOutSeedId)));

        var plan = Plan(registry, [], [collection], [SeedPlan("Silo", currentSeedId)], libraryItemIds: [agedOutSeedId]);

        var delete = Assert.Single(plan, plan => plan.Outcome == ManagedCollectionOutcome.Delete);
        Assert.Equal(collection.Id, delete.CollectionId);
        Assert.Equal(agedOutSeedId, delete.Source.SeedId);
        Assert.Equal("Because You Watched Severance", delete.CollectionName);
    }

    [Fact]
    public void Plan_KeepsARegisteredSeedWhoseItemIsGoneFromTheLibrary()
    {
        // Gone Seed: the SeedId is absent from the current library snapshot — the
        // item was deleted — so its Recommendation Collection is KEPT, frozen:
        // there is no Seed left to recompute members from.
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId)));

        var plan = Plan(registry, [], [collection], []).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(collection.Id, plan.CollectionId);
        Assert.Equal(CollectionSourceKind.Seed, plan.Source.Kind);
        Assert.Equal(seedId, plan.Source.SeedId);
        Assert.Equal("Because You Watched Severance", plan.CollectionName);
    }

    [Fact]
    public void Plan_KeepsTheRegisteredProviderIdWhenASeedsItemIsGone()
    {
        // The frozen keep preserves the registered provider id, so the adapter can
        // still resolve an external poster for a Seed that vanished from the library.
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId, new ProviderId(ProviderKind.Tvdb, "466439"))));

        var plan = Plan(registry, [], [collection], []).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(new ProviderId(ProviderKind.Tvdb, "466439"), plan.Source.ProviderId);
    }

    [Fact]
    public void Plan_DeletesTheStaleEntryWhenAGoneSeedsCollectionIsAlsoGone()
    {
        // Both the Seed and its collection are gone: there is nothing to freeze, so
        // the Delete outcome surfaces to drop the stale registry entry (the adapter
        // handles a collection that is already gone).
        var seedId = Guid.NewGuid();
        var registry = Registry((Guid.NewGuid(), SeedSource("Severance", seedId)));

        var plan = Plan(registry, [], [], libraryItemIds: []).Single();

        Assert.Equal(ManagedCollectionOutcome.Delete, plan.Outcome);
    }

    [Fact]
    public void Plan_NeverDeletesSeedsWhenRecommendationsAreDisabled()
    {
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId)));

        var plan = Plan(registry, [], [collection], [], recommendationsEnabled: false);

        Assert.Empty(plan);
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
        Assert.Equal(CollectionSourceKind.Category, plan.Source.Kind);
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
        Assert.Equal(CollectionSourceKind.Category, plan.Source.Kind);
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

    [Fact]
    public void Plan_CreatesRecommendationCollectionsForUnregisteredSeeds()
    {
        var seedId = Guid.NewGuid();
        var seedPlan = SeedPlan("Severance", seedId);

        var plan = Plan(ProvenanceRegistry.Empty, [], [], [seedPlan]).Single();

        Assert.Equal(ManagedCollectionOutcome.Create, plan.Outcome);
        Assert.Null(plan.CollectionId);
        Assert.Equal("Because You Watched Severance", plan.CollectionName);
        Assert.Equal(SeedSource("Severance", seedId), plan.Source);
    }

    [Fact]
    public void Plan_NeverAdoptsOrRenamesRecommendationCollections()
    {
        // Recommendation Collections have no 1.2.1 legacy: even on the first run,
        // an unregistered collection named like a Seed's collection is hand-made.
        var seedPlan = SeedPlan("Severance");
        var handMade = Collection("Because You Watched Severance");

        var plan = Plan(ProvenanceRegistry.Empty, [], [handMade], [seedPlan]);

        var create = Assert.Single(plan, item => item.Outcome == ManagedCollectionOutcome.Create);
        Assert.Null(create.CollectionId);
        Assert.DoesNotContain(plan, item => item.CollectionId == handMade.Id);
    }

    // ---- Empty-Seed suppression (issue #16, ADR 0001) ----

    [Fact]
    public void Plan_SuppressesASeedWithNoMatchingCandidates()
    {
        // A Seed whose plan has zero matching unwatched candidates yields no
        // plan at all: absence from the registry IS the suppressed state, and
        // the ordinary Create path runs on a later run once a candidate appears.
        var seedPlan = SeedPlan("Severance", memberIds: []);

        var plan = Plan(ProvenanceRegistry.Empty, [], [], [seedPlan]);

        Assert.Empty(plan);
    }

    [Fact]
    public void Plan_StillKeepsARegisteredSeedWithNoMatchingCandidates()
    {
        // Suppression is a creation-time decision only: a registered
        // Recommendation Collection that later empties out keeps its Keep-path
        // behavior — it stays registered and refills when candidates appear.
        var seedId = Guid.NewGuid();
        var collection = Collection("Because You Watched Severance");
        var registry = Registry((collection.Id, SeedSource("Severance", seedId)));
        var seedPlan = SeedPlan("Severance", seedId, memberIds: []);

        var plan = Plan(registry, [], [collection], [seedPlan]).Single();

        Assert.Equal(ManagedCollectionOutcome.Keep, plan.Outcome);
        Assert.Equal(collection.Id, plan.CollectionId);
    }

    [Fact]
    public void Plan_CreatesTheCollectionOnALaterRunOnceCandidatesAppear()
    {
        // The re-entry path: while the Seed has no candidates no plan is
        // emitted and nothing is registered; the moment a matching candidate
        // appears, the next run's plan is an ordinary fresh Create.
        var seedId = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty;

        var suppressed = Plan(registry, [], [], [SeedPlan("Severance", seedId, memberIds: [])]);
        Assert.Empty(suppressed);

        var created = Plan(registry, [], [], [SeedPlan("Severance", seedId, memberIds: [Guid.NewGuid()])]).Single();
        Assert.Equal(ManagedCollectionOutcome.Create, created.Outcome);
        Assert.Null(created.CollectionId);
        Assert.Equal("Because You Watched Severance", created.CollectionName);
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
        // membership, so they carry no rule. Seed sources carry no rule either —
        // a Recommendation Collection's members ride its
        // RecommendationCollectionPlan.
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

        var seedCreate = Plan(ProvenanceRegistry.Empty, [], [], [SeedPlan("Severance")]).Single();
        Assert.Null(seedCreate.Rule);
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
        var agedSeedCollection = Collection("Because You Watched Dark");
        var liveSeedCollection = Collection("Because You Watched Severance");
        var agedSeedId = Guid.NewGuid();
        var liveSeedId = Guid.NewGuid();
        var registry = Registry(
            (kept.Id, CategorySource("Horror")),
            (frozen.Id, CategorySource("Thriller")),
            (orphaned.Id, CategorySource("Drama")),
            (agedSeedCollection.Id, SeedSource("Dark", agedSeedId)),
            (liveSeedCollection.Id, SeedSource("Severance", liveSeedId)));
        var categories = new[] { Category("Horror", rule: rule), Category("Thriller", enabled: false), Category("Comedy", rule: rule) };
        var collections = new[] { kept, frozen, orphaned, agedSeedCollection, liveSeedCollection };
        var seeds = new[] { SeedPlan("Severance", liveSeedId) };

        var first = Plan(registry, categories, collections, seeds, libraryItemIds: [agedSeedId]);
        var second = Plan(registry, categories, collections, seeds, libraryItemIds: [agedSeedId]);

        // The run spans every outcome and both Keep intents, and repeats exactly.
        Assert.Equal(6, first.Count);
        Assert.Contains(first, plan => plan.KeepIntent == ManagedCollectionKeepIntent.Sync);
        Assert.Contains(first, plan => plan.KeepIntent == ManagedCollectionKeepIntent.Freeze);
        Assert.Equal(first, second);
    }
}
