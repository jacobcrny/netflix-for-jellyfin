using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the playlist reconciliation seam: the provenance
/// registry + the current per-user playlist plans + a snapshot of the owned
/// playlists in, one action per owned/registered playlist and plan entry out —
/// Create, Update, Delete, or Keep. Covers the ownership guard (unregistered,
/// hand-made playlists are never touched), name/member-diff detection, aged-out
/// Seeds deleting immediately, stale-entry pruning, (user, seed) key
/// independence, and deterministic ordering. Pure records only — no Jellyfin
/// types or mocks are involved.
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

    private static OwnedPlaylistSnapshot Owned(
        Guid playlistId,
        string name,
        Guid[]? memberIds,
        Guid userId,
        Guid seedId) =>
        new(playlistId, name, memberIds, userId, seedId);

    private static ProvenanceRegistry RegistryWithPlaylist(Guid userId, Guid seedId, string seedTitle, Guid? playlistId) =>
        ProvenanceRegistry.Empty.WithPlaylist(
            new PlaylistKey(userId, seedId),
            new ProvenanceSource(ProvenanceSourceKind.Seed, seedTitle, seedId, userId, playlistId));

    // ---- Create ----

    [Fact]
    public void Plan_CreatesAPlannedPlaylistThatIsNotOwned()
    {
        // A plan entry with no registry entry is not owned: the planner assigns
        // Create. Hand-made playlists are invisible to the planner — the
        // registry is the only ownership mechanism — so a same-named hand-made
        // playlist is never adopted or touched.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var plan = CollectionPlan(userId, seedId, "Severance");

        var actions = PlaylistReconciliationPlanner.Plan(ProvenanceRegistry.Empty, [plan], []);

        var action = Assert.Single(actions);
        Assert.Equal(PlaylistReconciliationOutcome.Create, action.Outcome);
        Assert.Null(action.PlaylistId);
        Assert.Equal(userId, action.UserId);
        Assert.Equal(seedId, action.SeedId);
        Assert.Equal("Because You Watched Severance", action.PlaylistName);
        Assert.Equal(plan.MemberIds, action.MemberIds);
        Assert.True(action.Source.IsPlaylist);
        Assert.Equal(userId, action.Source.UserId);
        Assert.Equal(seedId, action.Source.SeedId);
        Assert.Equal("Severance", action.Source.Name);
        Assert.Null(action.Source.PlaylistId);
    }

    // ---- Keep ----

    [Fact]
    public void Plan_KeepsAnOwnedPlaylistThatMatchesThePlanExactly()
    {
        // Owned, same name, same ranked members in the same order: the plan
        // states no action — the playlist already matches.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var members = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var plan = CollectionPlan(userId, seedId, "Severance", memberIds: members);
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", playlistId);
        var snapshot = Owned(playlistId, "Because You Watched Severance", members, userId, seedId);

        var action = Assert.Single(PlaylistReconciliationPlanner.Plan(registry, [plan], [snapshot]));

        Assert.Equal(PlaylistReconciliationOutcome.Keep, action.Outcome);
        Assert.Equal(playlistId, action.PlaylistId);
        Assert.Equal(userId, action.UserId);
        Assert.Equal(seedId, action.SeedId);
        Assert.Equal("Because You Watched Severance", action.PlaylistName);
        Assert.Equal(members, action.MemberIds);
        Assert.Equal(playlistId, action.Source.PlaylistId);
    }

    // ---- Update ----

    [Fact]
    public void Plan_UpdatesAnOwnedPlaylistWhoseNameDiffersFromThePlan()
    {
        // A hand-edited name does not stick: the plan's name wins, and the
        // plan's ranked members ride along — Update replaces both.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var members = new[] { Guid.NewGuid() };
        var plan = CollectionPlan(userId, seedId, "Severance", memberIds: members);
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", playlistId);
        var snapshot = Owned(playlistId, "Severance (hand-edited)", members, userId, seedId);

        var action = Assert.Single(PlaylistReconciliationPlanner.Plan(registry, [plan], [snapshot]));

        Assert.Equal(PlaylistReconciliationOutcome.Update, action.Outcome);
        Assert.Equal(playlistId, action.PlaylistId);
        Assert.Equal("Because You Watched Severance", action.PlaylistName);
        Assert.Equal(members, action.MemberIds);
        Assert.Equal(playlistId, action.Source.PlaylistId);
    }

    [Fact]
    public void Plan_UpdatesAnOwnedPlaylistWhoseMembersDifferFromThePlan()
    {
        // Members are ranked: a different set or a reordered list differs from
        // the plan, even when the name matches.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var planMembers = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var reordered = new[] { planMembers[2], planMembers[0], planMembers[1] };
        var plan = CollectionPlan(userId, seedId, "Severance", memberIds: planMembers);
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", playlistId);
        var snapshot = Owned(playlistId, "Because You Watched Severance", reordered, userId, seedId);

        var action = Assert.Single(PlaylistReconciliationPlanner.Plan(registry, [plan], [snapshot]));

        Assert.Equal(PlaylistReconciliationOutcome.Update, action.Outcome);
        Assert.Equal(playlistId, action.PlaylistId);
        Assert.Equal("Because You Watched Severance", action.PlaylistName);
        Assert.Equal(planMembers, action.MemberIds);
    }

    [Fact]
    public void Plan_UpdatesAnOwnedPlaylistWhoseMembersCouldNotBeDetermined()
    {
        // A snapshot that could not determine members cannot be proven to
        // match the plan: hand-edits to owned playlists are overwritten every
        // run, so the planner directs an Update rather than a Keep.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var members = new[] { Guid.NewGuid() };
        var plan = CollectionPlan(userId, seedId, "Severance", memberIds: members);
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", playlistId);
        var snapshot = Owned(playlistId, "Because You Watched Severance", null, userId, seedId);

        var action = Assert.Single(PlaylistReconciliationPlanner.Plan(registry, [plan], [snapshot]));

        Assert.Equal(PlaylistReconciliationOutcome.Update, action.Outcome);
        Assert.Equal(playlistId, action.PlaylistId);
        Assert.Equal(members, action.MemberIds);
    }

    // ---- Delete ----

    [Fact]
    public void Plan_DeletesAnOwnedPlaylistWhoseSeedAgedOutOfThePlan()
    {
        // The (user, seed) is no longer in the plan — the Seed aged out, the
        // user disappeared, or the Seed lost its Qualifying Results. The
        // playlist is Deleted immediately: no freeze, no orphan-cleanup
        // toggle gating (ADR 0002).
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", playlistId);
        var snapshot = Owned(playlistId, "Because You Watched Severance", [Guid.NewGuid()], userId, seedId);

        var action = Assert.Single(PlaylistReconciliationPlanner.Plan(registry, [], [snapshot]));

        Assert.Equal(PlaylistReconciliationOutcome.Delete, action.Outcome);
        Assert.Equal(playlistId, action.PlaylistId);
        Assert.Equal(userId, action.UserId);
        Assert.Equal(seedId, action.SeedId);
        Assert.Equal("Because You Watched Severance", action.PlaylistName);
        Assert.Empty(action.MemberIds);
        Assert.Equal(playlistId, action.Source.PlaylistId);
    }

    [Fact]
    public void Plan_DeletesAStaleRegistryEntryWhosePlaylistNoLongerExists()
    {
        // The registered playlist artifact is gone and the plan does not want
        // it: the Delete surfaces so the stale registry entry is pruned.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", playlistId);

        var action = Assert.Single(PlaylistReconciliationPlanner.Plan(registry, [], []));

        Assert.Equal(PlaylistReconciliationOutcome.Delete, action.Outcome);
        Assert.Equal(playlistId, action.PlaylistId);
        Assert.Equal(userId, action.UserId);
        Assert.Equal(seedId, action.SeedId);
    }

    [Fact]
    public void Plan_DeletesAnUnplannedRegistryEntryRecordedWithoutAnArtifactId()
    {
        // A registry entry whose (user, seed) left the plan and which never
        // recorded an artifact id: there is no artifact to delete, so the
        // Delete carries a null playlist id — the adapter drops the entry.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", null);

        var action = Assert.Single(PlaylistReconciliationPlanner.Plan(registry, [], []));

        Assert.Equal(PlaylistReconciliationOutcome.Delete, action.Outcome);
        Assert.Null(action.PlaylistId);
        Assert.Equal(userId, action.UserId);
        Assert.Equal(seedId, action.SeedId);
    }

    // ---- Create for registered keys ----

    [Fact]
    public void Plan_CreatesAPlannedPlaylistWhoseRegisteredArtifactIsGone()
    {
        // The plan still wants the playlist, but the registered artifact no
        // longer exists: Create it again. Registering under (user, seed)
        // replaces the stale entry with the new artifact id.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var members = new[] { Guid.NewGuid() };
        var plan = CollectionPlan(userId, seedId, "Severance", memberIds: members);
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", playlistId);

        var action = Assert.Single(PlaylistReconciliationPlanner.Plan(registry, [plan], []));

        Assert.Equal(PlaylistReconciliationOutcome.Create, action.Outcome);
        Assert.Null(action.PlaylistId);
        Assert.Equal(userId, action.UserId);
        Assert.Equal(seedId, action.SeedId);
        Assert.Equal("Because You Watched Severance", action.PlaylistName);
        Assert.Equal(members, action.MemberIds);
        Assert.Null(action.Source.PlaylistId);
        Assert.True(action.Source.IsPlaylist);
    }

    [Fact]
    public void Plan_CreatesAPlannedPlaylistRegisteredWithoutAnArtifactId()
    {
        // A registry entry recorded before artifact ids existed cannot be
        // matched against any playlist: the plan entry is Created, and
        // registering under (user, seed) overwrites the entry with the new
        // artifact id — the stale entry heals itself.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var plan = CollectionPlan(userId, seedId, "Severance");
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", null);

        var action = Assert.Single(PlaylistReconciliationPlanner.Plan(registry, [plan], []));

        Assert.Equal(PlaylistReconciliationOutcome.Create, action.Outcome);
        Assert.Null(action.PlaylistId);
        Assert.Null(action.Source.PlaylistId);
    }

    // ---- Ownership guard ----

    [Fact]
    public void Plan_NeverTouchesUnregisteredPlaylists()
    {
        // The hand-made playlist is outside the planner's world: identity comes
        // from the registry, so an unregistered playlist — even one with the
        // same name and members as the registered playlist — is never adopted,
        // updated, or deleted. Only registered artifacts receive actions.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var handmadeId = Guid.NewGuid();
        var members = new[] { Guid.NewGuid() };
        var plan = CollectionPlan(userId, seedId, "Severance", memberIds: members);
        var registry = RegistryWithPlaylist(userId, seedId, "Severance", playlistId);
        var registered = Owned(playlistId, "Because You Watched Severance", members, userId, seedId);
        var handmade = Owned(handmadeId, "Because You Watched Severance", members, userId, seedId);

        var actions = PlaylistReconciliationPlanner.Plan(registry, [plan], [registered, handmade]);

        var action = Assert.Single(actions);
        Assert.Equal(PlaylistReconciliationOutcome.Keep, action.Outcome);
        Assert.Equal(playlistId, action.PlaylistId);
        Assert.DoesNotContain(handmadeId, actions.Select(item => item.PlaylistId));
    }

    // ---- (user, seed) independence ----

    [Fact]
    public void Plan_TreatsTheSameSeedForDifferentUsersIndependently()
    {
        // Registry keys are (user, seed): the same title seeds separate
        // playlists for different users. Alice's playlist is owned and
        // matches the plan; Bob's is not owned yet, whatever Alice's looks like.
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var members = new[] { Guid.NewGuid() };
        var alicePlan = CollectionPlan(alice, seedId, "Severance", memberIds: members);
        var bobPlan = CollectionPlan(bob, seedId, "Severance", memberIds: members);
        var registry = RegistryWithPlaylist(alice, seedId, "Severance", playlistId);
        var snapshot = Owned(playlistId, "Because You Watched Severance", members, alice, seedId);

        var actions = PlaylistReconciliationPlanner.Plan(registry, [alicePlan, bobPlan], [snapshot]);

        Assert.Equal(2, actions.Count);
        var keep = Assert.Single(actions, item => item.Outcome == PlaylistReconciliationOutcome.Keep);
        Assert.Equal(alice, keep.UserId);
        Assert.Equal(seedId, keep.SeedId);
        Assert.Equal(playlistId, keep.PlaylistId);
        var create = Assert.Single(actions, item => item.Outcome == PlaylistReconciliationOutcome.Create);
        Assert.Equal(bob, create.UserId);
        Assert.Equal(seedId, create.SeedId);
        Assert.Null(create.PlaylistId);
    }

    [Fact]
    public void Plan_TreatsDifferentSeedsForTheSameUserIndependently()
    {
        // One user's two Seeds reconcile independently: a drifted playlist for
        // the first Seed is Updated while the second Seed's playlist is Created.
        var userId = Guid.NewGuid();
        var firstSeed = Guid.NewGuid();
        var secondSeed = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var firstPlan = CollectionPlan(userId, firstSeed, "Severance", memberIds: [Guid.NewGuid()]);
        var secondPlan = CollectionPlan(userId, secondSeed, "Silo");
        var registry = RegistryWithPlaylist(userId, firstSeed, "Severance", playlistId);
        var snapshot = Owned(playlistId, "Because You Watched Severance", [Guid.NewGuid(), Guid.NewGuid()], userId, firstSeed);

        var actions = PlaylistReconciliationPlanner.Plan(registry, [firstPlan, secondPlan], [snapshot]);

        Assert.Equal(2, actions.Count);
        var update = Assert.Single(actions, item => item.Outcome == PlaylistReconciliationOutcome.Update);
        Assert.Equal(firstSeed, update.SeedId);
        Assert.Equal(playlistId, update.PlaylistId);
        var create = Assert.Single(actions, item => item.Outcome == PlaylistReconciliationOutcome.Create);
        Assert.Equal(secondSeed, create.SeedId);
        Assert.Null(create.PlaylistId);
    }

    // ---- Determinism ----

    [Fact]
    public void Plan_ProducesIdenticalActionsForRepeatedRunsWithTheSameInput()
    {
        // Determinism: repeated runs over the same input produce the same
        // actions in the same order — whatever order the snapshot arrives in.
        var userId = Guid.NewGuid();
        var members = new[] { Guid.NewGuid() };
        var severancePlan = CollectionPlan(userId, Guid.NewGuid(), "Severance", memberIds: members);
        var siloPlan = CollectionPlan(userId, Guid.NewGuid(), "Silo", memberIds: members);
        var falloutSeed = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty
            .WithPlaylist(new PlaylistKey(userId, severancePlan.SeedId), new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", severancePlan.SeedId, userId, Guid.NewGuid()))
            .WithPlaylist(new PlaylistKey(userId, siloPlan.SeedId), new ProvenanceSource(ProvenanceSourceKind.Seed, "Silo", siloPlan.SeedId, userId, Guid.NewGuid()))
            .WithPlaylist(new PlaylistKey(userId, falloutSeed), new ProvenanceSource(ProvenanceSourceKind.Seed, "Fallout", falloutSeed, userId, Guid.NewGuid()));
        var snapshots = new[]
        {
            Owned(registry.Playlists[new PlaylistKey(userId, severancePlan.SeedId)].PlaylistId!.Value, "Because You Watched Severance", members, userId, severancePlan.SeedId),
            Owned(registry.Playlists[new PlaylistKey(userId, siloPlan.SeedId)].PlaylistId!.Value, "Because You Watched Silo", [Guid.NewGuid(), Guid.NewGuid()], userId, siloPlan.SeedId),
            Owned(registry.Playlists[new PlaylistKey(userId, falloutSeed)].PlaylistId!.Value, "Because You Watched Fallout", members, userId, falloutSeed),
        };

        var first = PlaylistReconciliationPlanner.Plan(registry, [severancePlan, siloPlan], snapshots);
        var second = PlaylistReconciliationPlanner.Plan(registry, [severancePlan, siloPlan], snapshots);
        var withReversedSnapshot = PlaylistReconciliationPlanner.Plan(registry, [severancePlan, siloPlan], snapshots.Reverse().ToArray());

        Assert.Equal(first.Count, second.Count);
        Assert.Equal(first.Count, withReversedSnapshot.Count);
        for (var i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].Outcome, second[i].Outcome);
            Assert.Equal(first[i].PlaylistId, second[i].PlaylistId);
            Assert.Equal(first[i].UserId, second[i].UserId);
            Assert.Equal(first[i].SeedId, second[i].SeedId);
            Assert.Equal(first[i].PlaylistName, second[i].PlaylistName);
            Assert.Equal(first[i].MemberIds, second[i].MemberIds);
            Assert.Equal(first[i].Outcome, withReversedSnapshot[i].Outcome);
            Assert.Equal(first[i].PlaylistId, withReversedSnapshot[i].PlaylistId);
            Assert.Equal(first[i].UserId, withReversedSnapshot[i].UserId);
            Assert.Equal(first[i].SeedId, withReversedSnapshot[i].SeedId);
        }

        // The shape itself: the planned actions in plan order, the aged-out
        // Delete after them.
        Assert.Equal(3, first.Count);
        Assert.Equal(PlaylistReconciliationOutcome.Keep, first[0].Outcome);
        Assert.Equal(PlaylistReconciliationOutcome.Update, first[1].Outcome);
        Assert.Equal(PlaylistReconciliationOutcome.Delete, first[2].Outcome);
    }

    [Fact]
    public void Plan_OrdersAgedOutDeletesByUserAndSeedWhateverTheRegistryOrder()
    {
        // Planned actions follow the plan order; aged-out Deletes follow in
        // (user, seed) key order, whatever order the registry enumerates in —
        // so repeated runs are stable.
        var users = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() }.OrderBy(user => user).ToArray();
        var (siloSeed, severanceSeed, falloutSeed) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var plan = CollectionPlan(users[0], Guid.NewGuid(), "Severance");
        var registry = ProvenanceRegistry.Empty
            .WithPlaylist(new PlaylistKey(users[2], siloSeed), new ProvenanceSource(ProvenanceSourceKind.Seed, "Silo", siloSeed, users[2]))
            .WithPlaylist(new PlaylistKey(users[0], severanceSeed), new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", severanceSeed, users[0], Guid.NewGuid()))
            .WithPlaylist(new PlaylistKey(users[1], falloutSeed), new ProvenanceSource(ProvenanceSourceKind.Seed, "Fallout", falloutSeed, users[1]));

        var actions = PlaylistReconciliationPlanner.Plan(registry, [plan], []);

        Assert.Equal(4, actions.Count);
        Assert.Equal(PlaylistReconciliationOutcome.Create, actions[0].Outcome);
        Assert.Equal(users[0], actions[0].UserId);
        Assert.Equal(PlaylistReconciliationOutcome.Delete, actions[1].Outcome);
        Assert.Equal(users[0], actions[1].UserId);
        Assert.Equal(PlaylistReconciliationOutcome.Delete, actions[2].Outcome);
        Assert.Equal(users[1], actions[2].UserId);
        Assert.Equal(PlaylistReconciliationOutcome.Delete, actions[3].Outcome);
        Assert.Equal(users[2], actions[3].UserId);
    }
}
