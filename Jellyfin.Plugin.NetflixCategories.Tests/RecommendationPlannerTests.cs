using Jellyfin.Plugin.NetflixCategories.Engine;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the per-user Recommendation Playlist planner:
/// item snapshots + per-user <see cref="UserWatchedState"/> + settings in,
/// <see cref="RecommendationPlaylistPlan"/>s out. Covers per-user pools and
/// rating-bar waivers, Seed selection and ranking, name dedup, deterministic
/// ordering, provider-ID suffix stripping, and the global toggle. No Jellyfin
/// types or mocks are involved.
/// </summary>
public class RecommendationPlannerTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);

    private static ItemSnapshot Item(
        string name = "",
        string[]? genres = null,
        string[]? persons = null,
        Guid? id = null,
        CategoryItemKind kind = CategoryItemKind.Movie,
        float? communityRating = null) => new(
            id ?? Guid.NewGuid(),
            kind,
            name,
            genres ?? [],
            [],
            null,
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            communityRating);

    private static UserWatchedState State(Guid userId, params (Guid ItemId, DateTime? LastPlayed)[] playback) =>
        new(
            userId,
            playback.Select(entry => entry.ItemId).ToList(),
            playback
                .Where(entry => entry.LastPlayed is not null)
                .ToDictionary(entry => entry.ItemId, entry => entry.LastPlayed!.Value));

    private static RecommendationSettings Settings(
        bool enabled = true,
        int seedCount = 5,
        int lookbackDays = 30) => new(enabled, seedCount, lookbackDays);

    private static IReadOnlyList<RecommendationPlaylistPlan> Plan(
        IEnumerable<ItemSnapshot> items,
        IReadOnlyCollection<UserWatchedState> userStates,
        RecommendationSettings? settings = null,
        int maxItems = 500) =>
        RecommendationPlanner.Plan(items, userStates, settings ?? Settings(), maxItems, Now);

    [Fact]
    public void Plan_ProducesOnePlanPerUsersSeedWithRankedMembers()
    {
        // The tracer bullet: one user, one recent User-Watched Seed, one
        // similar unwatched match — the run produces exactly one plan for
        // that user, named after the Seed, carrying the ranked member.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Dark Matter", genres: ["Drama"], id: Guid.Parse("77777777-7777-7777-7777-777777777777"));
        var match = Item(name: "Recommendation", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-3))) };

        var plans = Plan([seed, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal(userId, plan.UserId);
        Assert.Equal(seed.Id, plan.SeedId);
        Assert.Equal("Dark Matter", plan.SeedTitle);
        Assert.Equal("Because You Watched Dark Matter", plan.PlaylistName);
        Assert.Equal([match.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_ProducesAnEmptyPlanWhenDisabled()
    {
        // The toggle gates the per-user feature: even with a user state that
        // would ground a Seed, a disabled setting plans nothing.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Dark Matter", genres: ["Drama"]);
        var match = Item(name: "Recommendation", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-3))) };

        var plans = Plan([seed, match], states, Settings(enabled: false));

        Assert.Empty(plans);
    }

    [Fact]
    public void Plan_ProducesNoPlansForUsersWithoutState()
    {
        // Users are planned from their User-Watched state alone: with no
        // states the run plans nothing, however rich the library is.
        var seed = Item(name: "Dark Matter", genres: ["Drama"]);
        var match = Item(name: "Recommendation", genres: ["Drama"]);

        var plans = Plan([seed, match], []);

        Assert.Empty(plans);
    }

    [Fact]
    public void Plan_ExcludesOnlyTheUsersOwnUserWatchedItemsFromThePool()
    {
        // Another user's playback is not this user's history: a title only
        // user B User-Watched stays in user A's pool, while the title user A
        // User-Watched never enters it — for either user's plans.
        var userA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var userB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var seedA = Item(name: "Seed A", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var matchShared = Item(name: "Match Shared", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var matchBWatched = Item(name: "Match B Watched", genres: ["Drama"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var states = new[]
        {
            State(userA, (seedA.Id, Now.AddHours(-1))),
            State(userB, (matchBWatched.Id, Now.AddHours(-1))),
        };

        var plans = Plan([seedA, matchShared, matchBWatched], states);

        var planA = Assert.Single(plans.Where(plan => plan.UserId == userA));
        var planB = Assert.Single(plans.Where(plan => plan.UserId == userB));

        // A's pool holds matchBWatched (only B watched it) but not seedA (A's own Seed).
        Assert.Equal([matchBWatched.Id, matchShared.Id], planA.MemberIds);
        // B's pool holds seedA — A's User-Watched title is still fresh for B.
        Assert.Equal(matchBWatched.Id, planB.SeedId);
        Assert.Equal([matchShared.Id, seedA.Id], planB.MemberIds);
    }

    [Fact]
    public void Plan_SameTitleSeedsSeparatePlaylistsForDifferentUsers()
    {
        // The same User-Watched title seeds each user's own playlist: same
        // seed, same playlist name, but members drawn from each user's own
        // unwatched pool.
        var userA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var userB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var seed = Item(name: "Dark Matter", genres: ["Drama"], id: Guid.Parse("77777777-7777-7777-7777-777777777777"));
        var matchA = Item(name: "For A", genres: ["Drama"], id: Guid.Parse("88888888-8888-8888-8888-888888888888"));
        var matchB = Item(name: "For B", genres: ["Drama"], id: Guid.Parse("99999999-9999-9999-9999-999999999999"));
        var states = new[]
        {
            // matchB is User-Watched by A without a timestamp: out of A's pool, never a Seed.
            State(userA, (seed.Id, Now.AddHours(-1)), (matchB.Id, null)),
            State(userB, (seed.Id, Now.AddHours(-2)), (matchA.Id, null)),
        };

        var plans = Plan([seed, matchA, matchB], states);

        Assert.Equal(2, plans.Count);
        Assert.All(plans, plan =>
        {
            Assert.Equal(seed.Id, plan.SeedId);
            Assert.Equal("Because You Watched Dark Matter", plan.PlaylistName);
        });
        Assert.Equal([matchA.Id], plans.Where(plan => plan.UserId == userA).Single().MemberIds);
        Assert.Equal([matchB.Id], plans.Where(plan => plan.UserId == userB).Single().MemberIds);
    }

    [Fact]
    public void Plan_GivesEachUsersPlansGroundedInThatUsersOwnSeeds()
    {
        // A user's plans never depend on another user's playback: each user's
        // Seed is grounded in that user's own recent history, and each Seed
        // grounds only the similar items in that user's pool.
        var userA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var userB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var seedA = Item(name: "Drama Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var seedB = Item(name: "Comedy Seed", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var comedyMatch = Item(name: "Comedy Match", genres: ["Comedy"], id: Guid.Parse("44444444-4444-4444-4444-444444444444"));
        var states = new[]
        {
            State(userA, (seedA.Id, Now.AddHours(-1))),
            State(userB, (seedB.Id, Now.AddHours(-2))),
        };

        var plans = Plan([seedA, seedB, dramaMatch, comedyMatch], states);

        Assert.Equal(2, plans.Count);
        var planA = plans.Where(plan => plan.UserId == userA).Single();
        var planB = plans.Where(plan => plan.UserId == userB).Single();
        Assert.Equal(seedA.Id, planA.SeedId);
        Assert.Equal([dramaMatch.Id], planA.MemberIds);
        Assert.Equal(seedB.Id, planB.SeedId);
        Assert.Equal([comedyMatch.Id], planB.MemberIds);
    }
}