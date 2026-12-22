using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the playlist-era migration seam: the
/// provenance registry plus the current Recommendation Collection plans in,
/// pure deletion lists out — one per playlist-era Recommendation Playlist to
/// delete (superseded artifacts) and one per out-of-plan Recommendation
/// Collection to delete (genre-deduplication losers, gone Seeds). Covers the
/// ownership guard (unregistered, hand-made artifacts are invisible — the
/// registry is the only ownership proof), prune-only deletions for entries
/// recorded without an artifact id, (user, seed) key independence, and
/// deterministic ordering. Pure records only — no Jellyfin types or mocks are
/// involved.
/// </summary>
public class PlaylistReconciliationPlannerTests
{
    private static RecommendationCollectionPlan CollectionPlan(
        Guid userId,
        Guid seedId,
        string seedTitle,
        string? collectionName = null,
        Guid[]? memberIds = null) =>
        new(userId, seedId, seedTitle, collectionName ?? $"Because You Watched {seedTitle}", memberIds ?? [Guid.NewGuid()]);

    private static ProvenanceRegistry RegistryWithPlaylist(Guid userId, Guid seedId, string seedTitle, Guid? playlistId) =>
        ProvenanceRegistry.Empty.WithPlaylist(
            new PlaylistKey(userId, seedId),
            new ProvenanceSource(ProvenanceSourceKind.Seed, seedTitle, seedId, userId, playlistId));

    // ---- Playlist migration (ticket #50) ----

    [Fact]
    public void PlanPlaylistMigration_PlansEveryRegisteredPlaylistForDeletion()
    {
        // Every entry of the registry's Playlists map is a playlist-era
        // Recommendation Playlist the plugin owns (ADR 0004): playlists are
        // superseded by Recommendation Collections, so each entry plans one
        // deletion carrying its artifact id and registered source — the
        // registry is the only ownership proof, and hand-made playlists are
        // invisible by construction.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", playlistId);

        var deletion = Assert.Single(PlaylistReconciliationPlanner.PlanPlaylistMigration(registry));

        Assert.Equal(new PlaylistKey(userId, seedId), deletion.Key);
        Assert.Equal(playlistId, deletion.PlaylistId);
        Assert.Equal(ProvenanceSourceKind.Seed, deletion.Source.Kind);
        Assert.Equal("Severance", deletion.Source.Name);
        Assert.Equal(userId, deletion.Source.UserId);
        Assert.Equal(seedId, deletion.Source.SeedId);
    }

    [Fact]
    public void PlanPlaylistMigration_PlansPruneOnlyDeletionForEntryWithoutAnArtifactId()
    {
        // An entry recorded before artifact ids existed carries no artifact
        // id: it plans a deletion with a null playlist id — the adapter drops
        // the entry only, never name-matching a playlist. A hand-made
        // playlist with the same name is never touched.
        var userId = Guid.NewGuid();
        var registry = RegistryWithPlaylist(userId, Guid.NewGuid(), "Severance", null);

        var deletion = Assert.Single(PlaylistReconciliationPlanner.PlanPlaylistMigration(registry));

        Assert.Null(deletion.PlaylistId);
        Assert.Equal(userId, deletion.Key.UserId);
    }

    [Fact]
    public void PlanPlaylistMigration_OrdersDeletionsByUserAndSeedWhateverTheRegistryOrder()
    {
        // Deletions come in (user, seed) key order, whatever order the
        // registry enumerates in — repeated runs are stable.
        var users = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() }.OrderBy(user => user).ToArray();
        var (siloSeed, severanceSeed, falloutSeed) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var registry = ProvenanceRegistry.Empty
            .WithPlaylist(new PlaylistKey(users[2], siloSeed), new ProvenanceSource(ProvenanceSourceKind.Seed, "Silo", siloSeed, users[2], Guid.NewGuid()))
            .WithPlaylist(new PlaylistKey(users[0], severanceSeed), new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", severanceSeed, users[0], Guid.NewGuid()))
            .WithPlaylist(new PlaylistKey(users[1], falloutSeed), new ProvenanceSource(ProvenanceSourceKind.Seed, "Fallout", falloutSeed, users[1], Guid.NewGuid()));

        var deletions = PlaylistReconciliationPlanner.PlanPlaylistMigration(registry);

        Assert.Equal(3, deletions.Count);
        Assert.Equal(users[0], deletions[0].Key.UserId);
        Assert.Equal(severanceSeed, deletions[0].Key.SeedId);
        Assert.Equal(users[1], deletions[1].Key.UserId);
        Assert.Equal(falloutSeed, deletions[1].Key.SeedId);
        Assert.Equal(users[2], deletions[2].Key.UserId);
        Assert.Equal(siloSeed, deletions[2].Key.SeedId);
    }

    [Fact]
    public void PlanPlaylistMigration_PlansNothingForAnEmptyRegistry()
    {
        // An empty registry owns no playlists: a lost or first-run registry
        // leaves every playlist — hand-made or orphaned — untouched.
        Assert.Empty(PlaylistReconciliationPlanner.PlanPlaylistMigration(ProvenanceRegistry.Empty));
    }

    // ---- Recommendation Collection cleanup (ticket #50) ----

    [Fact]
    public void PlanCollectionCleanup_DeletesRegisteredCollectionWhoseSeedLeftThePlan()
    {
        // A registered user-owned Recommendation Collection whose (user,
        // seed) is not in the current plan — the Seed lost genre
        // deduplication, or its membership fell away — plans one deletion.
        var userId = Guid.NewGuid();
        var collectionId = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty.With(
            collectionId,
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", Guid.NewGuid(), userId));
        var plan = CollectionPlan(userId, Guid.NewGuid(), "Silo");

        var deletion = Assert.Single(PlaylistReconciliationPlanner.PlanCollectionCleanup(registry, [plan]));

        Assert.Equal(collectionId, deletion.CollectionId);
        Assert.Equal(userId, deletion.Source.UserId);
        Assert.Equal("Severance", deletion.Source.Name);
    }

    [Fact]
    public void PlanCollectionCleanup_DeletesCollectionWhoseSeedWasDeleted()
    {
        // No frozen-gone semantics: a deleted Seed can never re-enter the
        // plan, so its collection's key falls out and the cleanup deletes
        // the BoxSet — the collection goes with the Seed's absence.
        var userId = Guid.NewGuid();
        var collectionId = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty.With(
            collectionId,
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", Guid.NewGuid(), userId));

        var deletion = Assert.Single(PlaylistReconciliationPlanner.PlanCollectionCleanup(registry, []));

        Assert.Equal(collectionId, deletion.CollectionId);
    }

    [Fact]
    public void PlanCollectionCleanup_KeepsCollectionsWhoseKeyIsStillInCurrentPlan()
    {
        // Entries whose (user, seed) is in the current plan are not cleanup
        // targets — the #49 path creates, updates, or deletes those BoxSets.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty.With(
            Guid.NewGuid(),
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId));
        var plan = CollectionPlan(userId, seedId, "Severance");

        Assert.Empty(PlaylistReconciliationPlanner.PlanCollectionCleanup(registry, [plan]));
    }

    [Fact]
    public void PlanCollectionCleanup_KeepsAKeyMatchedCollectionWhoseSeedWasRenamed()
    {
        // Keys are (user, seed), not names: the Seed was renamed, so the plan
        // carries the new title under the same ids — the entry matches its
        // plan key and is left alone; #49's rename path renames the BoxSet.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty.With(
            Guid.NewGuid(),
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance (old title)", seedId, userId));
        var plan = CollectionPlan(userId, seedId, "Severance");

        Assert.Empty(PlaylistReconciliationPlanner.PlanCollectionCleanup(registry, [plan]));
    }

    [Fact]
    public void PlanCollectionCleanup_NeverTouchesUnregisteredCollections()
    {
        // The registry is the only ownership proof: a hand-made collection —
        // even one named exactly like a planned Recommendation Collection —
        // appears in neither input and is never targeted. Cleanup emits only
        // the unplanned registered entry.
        var userId = Guid.NewGuid();
        var collectionId = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty.With(
            collectionId,
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", Guid.NewGuid(), userId));
        var plan = CollectionPlan(userId, Guid.NewGuid(), "Severance");

        var deletion = Assert.Single(PlaylistReconciliationPlanner.PlanCollectionCleanup(registry, [plan]));

        Assert.Equal(collectionId, deletion.CollectionId);
    }

    [Fact]
    public void PlanCollectionCleanup_IgnoresCategoryAndLegacyHouseholdEntries()
    {
        // Category entries belong to the ManagedCollectionPlanner and
        // user-less Seed entries to the legacy migration
        // (PlanLegacyMigration): cleanup targets only the user-owned
        // Recommendation Collections.
        var registry = ProvenanceRegistry.Empty
            .With(Guid.NewGuid(), new ProvenanceSource(ProvenanceSourceKind.Category, "Movies"))
            .With(Guid.NewGuid(), new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance"));

        Assert.Empty(PlaylistReconciliationPlanner.PlanCollectionCleanup(registry, []));
    }

    [Fact]
    public void PlanCollectionCleanup_TreatsTheSameSeedForDifferentUsersIndependently()
    {
        // Cleanup keys are (user, seed): Bob's plan still contains the seed,
        // Alice's does not — only Alice's collection is cleaned up.
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty
            .With(Guid.NewGuid(), new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, alice))
            .With(Guid.NewGuid(), new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, bob));
        var bobPlan = CollectionPlan(bob, seedId, "Severance");

        var deletion = Assert.Single(PlaylistReconciliationPlanner.PlanCollectionCleanup(registry, [bobPlan]));

        Assert.Equal(alice, deletion.Source.UserId);
    }

    [Fact]
    public void PlanCollectionCleanup_OrdersDeletionsByCollectionIdWhateverTheRegistryOrder()
    {
        // Deletions come in collection-id order, whatever order the registry
        // enumerates in — repeated runs are stable.
        var userId = Guid.NewGuid();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() }.OrderBy(id => id).ToArray();
        var registry = ProvenanceRegistry.Empty
            .With(ids[2], new ProvenanceSource(ProvenanceSourceKind.Seed, "Silo", Guid.NewGuid(), userId))
            .With(ids[0], new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", Guid.NewGuid(), userId))
            .With(ids[1], new ProvenanceSource(ProvenanceSourceKind.Seed, "Fallout", Guid.NewGuid(), userId));

        var deletions = PlaylistReconciliationPlanner.PlanCollectionCleanup(registry, []);

        Assert.Equal(3, deletions.Count);
        Assert.Equal(ids[0], deletions[0].CollectionId);
        Assert.Equal(ids[1], deletions[1].CollectionId);
        Assert.Equal(ids[2], deletions[2].CollectionId);
    }

    [Fact]
    public void PlanCollectionCleanup_PlansNothingForAnEmptyRegistry()
    {
        Assert.Empty(PlaylistReconciliationPlanner.PlanCollectionCleanup(ProvenanceRegistry.Empty, []));
    }
}
