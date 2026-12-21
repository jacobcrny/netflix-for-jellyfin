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

    private static UserWatchedState State(Guid userId, params (Guid ItemId, DateTime LastPlayed)[] playback) =>
        new(
            userId,
            playback.Select(entry => entry.ItemId).ToList(),
            playback.ToDictionary(entry => entry.ItemId, entry => entry.LastPlayed));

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
}