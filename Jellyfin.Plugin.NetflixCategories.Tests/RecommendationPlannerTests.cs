using Jellyfin.Plugin.NetflixCategories.Engine;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the per-user Recommendation Collection planner:
/// item snapshots + per-user <see cref="UserWatchedState"/> + settings in,
/// <see cref="RecommendationCollectionPlan"/>s out. Covers per-user pools and
/// rating-bar waivers, Seed selection and ranking, name dedup, deterministic
/// ordering, provider-ID suffix stripping, Nameless Item skipping, and the
/// global toggle. No Jellyfin types or mocks are involved.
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
            communityRating,
            Persons: persons);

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

    private static IReadOnlyList<RecommendationCollectionPlan> Plan(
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

    [Fact]
    public void Plan_DecidesTheRatingBarPerUserPool()
    {
        // The 7.0 bar and its waiver are decided against each user's pool
        // alone: the same below-bar match is excluded from user A's plan
        // (A's pool holds an 8.0 item, so the bar is active) yet qualifies
        // for user B (B's pool holds nothing highly rated, so the bar is
        // waived for B).
        var userA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var userB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var seedA = Item(name: "Seed A", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var seedB = Item(name: "Seed B", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var lowMatch = Item(name: "Low Match", genres: ["Drama"], communityRating: 6.9f, id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var highMatch = Item(name: "High Match", genres: ["Drama"], communityRating: 8.0f, id: Guid.Parse("44444444-4444-4444-4444-444444444444"));
        var states = new[]
        {
            State(userA, (seedA.Id, Now.AddHours(-1))),
            // highMatch is User-Watched by B without a timestamp: out of B's
            // pool and never a Seed for B.
            State(userB, (seedB.Id, Now.AddHours(-2)), (highMatch.Id, null)),
        };

        var plans = Plan([seedA, seedB, lowMatch, highMatch], states);

        var planA = plans.Where(plan => plan.UserId == userA).Single();
        var planB = plans.Where(plan => plan.UserId == userB).Single();

        // A's bar is active (its pool holds an 8.0): only highMatch qualifies.
        Assert.Equal([highMatch.Id], planA.MemberIds);
        // B's bar is waived (its pool holds nothing highly rated): lowMatch
        // and seedA qualify on similarity alone.
        Assert.Equal([lowMatch.Id, seedA.Id], planB.MemberIds);
    }

    [Fact]
    public void Plan_WaivesTheRatingBarWhenTheUsersOwnPoolIsUnrated()
    {
        // The per-user valve: nothing in this user's pool reaches 7.0, so the
        // rating requirement is waived for this user — similarity alone
        // decides membership, 6.9 and unrated alike.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"]);
        var sixPointNine = Item(name: "Six Point Nine", genres: ["Drama"], communityRating: 6.9f);
        var unrated = Item(name: "Unrated", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, sixPointNine, unrated], states);

        var plan = Assert.Single(plans);
        Assert.Equal([sixPointNine.Id, unrated.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_KeepsTheRatingBarWhenTheUsersPoolHasARatedItem()
    {
        // The valve is per-user, not library-wide: an unrelated 8.0 in the
        // user's own pool keeps the bar active, so a Seed whose only match is
        // rated below the bar grounds no Qualifying Result and is never planned.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"]);
        var sixPointNine = Item(name: "Six Point Nine", genres: ["Drama"], communityRating: 6.9f);
        var unrelated = Item(name: "Unrelated", genres: ["Comedy"], communityRating: 8.0f);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, sixPointNine, unrelated], states);

        Assert.Empty(plans);
    }

    [Fact]
    public void Plan_LogsAtInformationOncePerWaivedUser()
    {
        // The waiver is the planner's one logging event, per user: each user
        // whose pool holds nothing highly rated records one Information entry
        // naming that user; a user with the bar active records nothing.
        var logger = new RecordingLogger();
        var userA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var userB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var userC = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var seed = Item(name: "Seed", genres: ["Drama"]);
        var lowMatch = Item(name: "Low Match", genres: ["Drama"]);
        var highItem = Item(name: "High Item", genres: ["Drama"], communityRating: 8.0f);
        var states = new[]
        {
            State(userA, (seed.Id, Now.AddHours(-1))),
            State(userB, (seed.Id, Now.AddHours(-2)), (highItem.Id, null)),
            State(userC, (seed.Id, Now.AddHours(-3)), (highItem.Id, null)),
        };

        RecommendationPlanner.Plan([seed, lowMatch, highItem], states, Settings(), 500, Now, logger);

        // A's pool holds the 8.0 item: bar active, silent. B and C: waived.
        Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Information));
        Assert.Contains(logger.Entries, entry => entry.Message.Contains(userB.ToString(), StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry => entry.Message.Contains(userC.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains(userA.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_LogsTheWaiverEvenWhenTheUsersPoolIsEmpty()
    {
        // The waiver is decided against the pool alone: a user whose pool is
        // empty — they have User-Watched everything — has nothing reaching
        // 7.0, so the waiver fires for them too.
        var logger = new RecordingLogger();
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"]);
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1)), (match.Id, Now.AddHours(-2))) };

        RecommendationPlanner.Plan([seed, match], states, Settings(), 500, Now, logger);

        Assert.Single(logger.Entries.Where(entry => entry.Level == LogLevel.Information));
    }

    [Fact]
    public void Plan_StaysQuietWhenNoUsersWaiveTheRatingBar()
    {
        // Neither logging event fires on a healthy run: the bar is active
        // for every user, and no Nameless Items were skipped — the run is
        // silent.
        var logger = new RecordingLogger();
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"]);
        var match = Item(name: "Match", genres: ["Drama"], communityRating: 8.0f);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        RecommendationPlanner.Plan([seed, match], states, Settings(), 500, Now, logger);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void Plan_RanksSeedsByQualifyingResultCountRatherThanRecency()
    {
        // Quality beats recency: an older User-Watched item with more
        // Qualifying Results wins the Seed slot over a more recently
        // User-Watched one with fewer.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var rich = Item(name: "Rich", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var poor = Item(name: "Poor", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var richMatchA = Item(name: "Rich Match A", genres: ["Drama"]);
        var richMatchB = Item(name: "Rich Match B", genres: ["Drama"]);
        var poorMatch = Item(name: "Poor Match", genres: ["Comedy"]);
        var states = new[] { State(userId, (rich.Id, Now.AddDays(-3)), (poor.Id, Now.AddHours(-1))) };

        // Input order is deliberately scrambled: the planner ranks by result count.
        var plans = Plan([poorMatch, poor, richMatchB, rich, richMatchA], states);

        Assert.Equal([rich.Name, poor.Name], plans.Select(plan => plan.SeedTitle));
        Assert.All(plans, plan => Assert.NotEmpty(plan.MemberIds));
    }

    [Fact]
    public void Plan_BreaksSeedTiesDeterministicallyByRecencyThenNameThenId()
    {
        // Equal Qualifying Result counts fall to last-played recency (the most
        // recent "Zeta" leads despite losing on name), then to name, then to
        // id (the two "Same" items).
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var recentZeta = Item(name: "Zeta", genres: ["Drama"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var olderAlpha = Item(name: "Alpha", genres: ["Drama"], id: Guid.Parse("44444444-4444-4444-4444-444444444444"));
        var olderSameLow = Item(name: "Same", genres: ["Drama"], id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var olderSameHigh = Item(name: "Same", genres: ["Drama"], id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (recentZeta.Id, Now.AddHours(-1)), (olderAlpha.Id, Now.AddHours(-2)), (olderSameLow.Id, Now.AddHours(-2)), (olderSameHigh.Id, Now.AddHours(-2))) };

        var plans = Plan([olderSameHigh, recentZeta, olderAlpha, match, olderSameLow], states);

        Assert.Equal(["Zeta", "Alpha", "Same"], plans.Select(plan => plan.SeedTitle));
        Assert.Equal(olderSameLow.Id, plans[2].SeedId);
    }

    [Fact]
    public void Plan_CapsSeedsAtTheConfiguredCount()
    {
        // Every title has exactly one Qualifying Result: the counts tie, so the
        // recency tie-break decides — and the run still plans exactly SeedCount.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var items = Enumerable.Range(0, 4)
            .Select(i => Item(name: $"Title {i}", genres: ["Drama"]))
            .ToList();
        items.Add(Item(name: "Shared Match", genres: ["Drama"]));
        var states = new[] { State(userId, items.Take(4).Select((item, i) => ((Guid, DateTime?))(item.Id, Now.AddHours(-i))).ToArray()) };

        var plans = Plan(items, states, Settings(seedCount: 2));

        Assert.Equal(["Title 0", "Title 1"], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_CapsSeedsAtTheSharedMaxSeedCount()
    {
        // More User-Watched items and a higher requested count than the shared
        // cap: a run plans exactly ConfigurationDefaults.MaxSeedCount
        // Recommendation Collections per user — the same cap the settings page
        // reflects for its seeds input. Every title carries one Qualifying
        // Result, so the count ties and recency decides the order the cap cuts.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var items = Enumerable.Range(0, ConfigurationDefaults.MaxSeedCount + 10)
            .Select(i => Item(name: $"Title {i}", genres: ["Drama"]))
            .ToList();
        items.Add(Item(name: "Shared Match", genres: ["Drama"]));
        var states = new[] { State(userId, items.Take(ConfigurationDefaults.MaxSeedCount + 10).Select((item, i) => ((Guid, DateTime?))(item.Id, Now.AddMinutes(-i))).ToArray()) };

        var plans = Plan(items, states, Settings(seedCount: ConfigurationDefaults.MaxSeedCount + 100));

        Assert.Equal(ConfigurationDefaults.MaxSeedCount, plans.Count);
    }

    [Fact]
    public void Plan_SelectsOnlyUserWatchedItemsWithinTheLookbackWindow()
    {
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var recent = Item(name: "Recent", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var agedOut = Item(name: "Aged Out", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (recent.Id, Now.AddDays(-2)), (agedOut.Id, Now.AddDays(-31))) };

        var plans = Plan([agedOut, match, recent], states, Settings(lookbackDays: 30));

        Assert.Equal([recent.Name], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_TreatsTheLookbackWindowEdgeAsInclusive()
    {
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var atEdge = Item(name: "At Edge", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var justOutside = Item(name: "Just Outside", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (atEdge.Id, Now.AddDays(-30)), (justOutside.Id, Now.AddDays(-30).AddMinutes(-1))) };

        var plans = Plan([justOutside, atEdge, match], states, Settings(lookbackDays: 30));

        Assert.Equal([atEdge.Name], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_SkipsUserWatchedItemsWithoutALastPlayedTimestamp()
    {
        // A User-Watched item with no last-played timestamp for the user cannot
        // be recency-ranked, so it never grounds a Recommendation Collection.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var playedNoDate = Item(name: "Played No Date", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var dated = Item(name: "Dated", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (playedNoDate.Id, null), (dated.Id, Now.AddHours(-1))) };

        var plans = Plan([playedNoDate, dated, match], states);

        Assert.Equal([dated.Name], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_SkipsSeedsWithoutAName()
    {
        // A nameless item cannot ground a "Because You Watched {Title}" name.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var nameless = Item(name: "   ", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var named = Item(name: "Named", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (nameless.Id, Now.AddHours(-1)), (named.Id, Now.AddHours(-2))) };

        var plans = Plan([nameless, named, match], states);

        Assert.Equal([named.Name], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_DeduplicatesSeedsByNameKeepingTheBestRanked()
    {
        // Two versions of the same title share one playlist name: the dedup
        // keeps the best-ranked version — most Qualifying Results first, with
        // recency only as the tie-break (case-insensitive).
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var weakerNewer = Item(name: "Hamlet", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var strongerOlder = Item(name: "hamlet", genres: ["Drama", "Action"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"]);
        var actionMatch = Item(name: "Action Match", genres: ["Action"]);
        var states = new[] { State(userId, (weakerNewer.Id, Now.AddHours(-1)), (strongerOlder.Id, Now.AddDays(-5))) };

        var plans = Plan([weakerNewer, strongerOlder, dramaMatch, actionMatch], states);

        var plan = Assert.Single(plans);
        Assert.Equal(strongerOlder.Id, plan.SeedId);
        Assert.Equal("hamlet", plan.SeedTitle);
        Assert.Equal("Because You Watched hamlet", plan.PlaylistName);
    }

    [Fact]
    public void Plan_DeduplicatesSeedsByCleanedNameKeepingTheMostRecent()
    {
        // A raw and a cleaned variant of one title share one playlist name: the
        // dedup key is the cleaned name, so the two never plan duplicate
        // playlists. Both carry one Qualifying Result, so the recency
        // tie-break decides the winner.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var rawVariant = Item(name: "Hamlet {tvdb-111}", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var cleanVariant = Item(name: "Hamlet", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (rawVariant.Id, Now.AddDays(-5)), (cleanVariant.Id, Now.AddHours(-1))) };

        var plans = Plan([rawVariant, cleanVariant, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal(cleanVariant.Id, plan.SeedId);
        Assert.Equal("Hamlet", plan.SeedTitle);
        Assert.Equal("Because You Watched Hamlet", plan.PlaylistName);
    }

    [Fact]
    public void Plan_ProducesNoPlanForASeedWithoutQualifyingResults()
    {
        // A Recommendation Collection must be grounded in its Seed: pool items
        // sharing neither a genre nor a person never make the playlist, even
        // with cap room left — and a Seed left with zero Qualifying Results is
        // never planned at all, so no empty member list can escape the planner.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Horror"], persons: ["Alice"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var unrelated = Item(name: "Unrelated", genres: ["Comedy"], persons: ["Bob"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, unrelated], states);

        Assert.Empty(plans);
    }

    [Fact]
    public void Plan_RanksMembersByGenreOverlap()
    {
        // More shared genres means a higher similarity score: the two-genre
        // candidate outranks the one-genre candidate, and the zero-overlap
        // candidate is dropped — a playlist must be grounded in its Seed.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Action", "Sci-Fi"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var twoGenres = Item(name: "Two", genres: ["Action", "Sci-Fi", "Drama"]);
        var oneGenre = Item(name: "One", genres: ["Action"]);
        var noOverlap = Item(name: "None", genres: ["Comedy"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, twoGenres, oneGenre, noOverlap], states);

        var plan = Assert.Single(plans);
        Assert.Equal([twoGenres.Id, oneGenre.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_RanksMembersBySharedPersonAlone()
    {
        // Shared cast/crew is a signal on its own: with no genre overlap, two
        // shared persons outrank one, and a non-shared person grounds nothing.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", persons: ["Alice", "Bob"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var twoShared = Item(name: "Two", persons: ["Alice", "Bob"]);
        var oneShared = Item(name: "One", persons: ["Bob"]);
        var noneShared = Item(name: "None", persons: ["Carol"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, twoShared, oneShared, noneShared], states);

        var plan = Assert.Single(plans);
        Assert.Equal([twoShared.Id, oneShared.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_WeightsGenreOverlapAbovePersonOverlap()
    {
        // Scores pin the weights (genre = 3, person = 2): one genre + one
        // person = 5 beats two persons = 4 beats one genre = 3.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], persons: ["Alice", "Bob"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var genreAndPerson = Item(name: "GP", genres: ["Drama"], persons: ["Alice"]);
        var twoPersons = Item(name: "PP", persons: ["Alice", "Bob"]);
        var oneGenre = Item(name: "OG", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, genreAndPerson, twoPersons, oneGenre], states);

        var plan = Assert.Single(plans);
        Assert.Equal([genreAndPerson.Id, twoPersons.Id, oneGenre.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_MatchesGenresAndPersonsCaseInsensitively()
    {
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["action"], persons: ["Jane Doe"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var candidate = Item(name: "Candidate", genres: ["Action"], persons: ["jane doe"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, candidate], states);

        var plan = Assert.Single(plans);
        Assert.Equal([candidate.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_BreaksMemberTiesByNameThenId()
    {
        // Equal scores fall to name (case-insensitive), then to id: the two
        // "Same" candidates order by id.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var zebra = Item(name: "Zebra", genres: ["Drama"], id: Guid.Parse("55555555-5555-5555-5555-555555555555"));
        var apple = Item(name: "Apple", genres: ["Drama"], id: Guid.Parse("66666666-6666-6666-6666-666666666666"));
        var sameNameLow = Item(name: "Same", genres: ["Drama"], id: Guid.Parse("00000000-0000-0000-0000-000000000003"));
        var sameNameHigh = Item(name: "Same", genres: ["Drama"], id: Guid.Parse("00000000-0000-0000-0000-000000000004"));
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, zebra, apple, sameNameHigh, sameNameLow], states);

        var plan = Assert.Single(plans);
        Assert.Equal([apple.Id, sameNameLow.Id, sameNameHigh.Id, zebra.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_CapsMembersAtMaxItemsPerCategory()
    {
        // The global per-playlist cap cuts the ranked members: the first three
        // by rank survive, the rest are dropped.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var candidates = Enumerable.Range(0, 10)
            .Select(i => Item(name: $"Candidate {i:D2}", genres: ["Drama"]))
            .ToList();
        var items = new List<ItemSnapshot> { seed };
        items.AddRange(candidates);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan(items, states, maxItems: 3);

        var plan = Assert.Single(plans);
        Assert.Equal([candidates[0].Id, candidates[1].Id, candidates[2].Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_TreatsMaxItemsBelowOneAsOne()
    {
        // Same clamping policy as the Category Engine (MemberCap): a cap below
        // one behaves as one.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var first = Item(name: "First", genres: ["Drama"]);
        var second = Item(name: "Second", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, first, second], states, maxItems: 0);

        var plan = Assert.Single(plans);
        Assert.Equal([first.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_CapsMembersAtFiveHundred()
    {
        // The shared member cap, same rule as the Category Engine: a requested
        // cap above 500 behaves as 500.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var candidates = Enumerable.Range(0, 501)
            .Select(i => Item(name: $"Candidate {i:D3}", genres: ["Drama"]))
            .ToList();
        var items = new List<ItemSnapshot> { seed };
        items.AddRange(candidates);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan(items, states, maxItems: 1000);

        var plan = Assert.Single(plans);
        Assert.Equal(500, plan.MemberIds.Count);
        Assert.Equal(candidates[0].Id, plan.MemberIds[0]);
        Assert.DoesNotContain(candidates[500].Id, plan.MemberIds);
    }

    [Fact]
    public void Plan_NamesPlaylistsBecauseYouWatchedWithoutUsernamePrefix()
    {
        // The playlist name is "Because You Watched {Title}" — no username
        // prefix: the playlist is already private to its owner.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Dark Matter", genres: ["Drama"], id: Guid.Parse("77777777-7777-7777-7777-777777777777"));
        var match = Item(name: "Recommendation", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-3))) };

        var plans = Plan([seed, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal("Dark Matter", plan.SeedTitle);
        Assert.Equal("Because You Watched Dark Matter", plan.PlaylistName);
        Assert.DoesNotContain(userId.ToString(), plan.PlaylistName, StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_StripsProviderIdSuffixesFromSeedAndPlaylistNames()
    {
        // Jellyfin appends provider-metadata suffixes like "{tvdb-…}" to some
        // item names; the Seed title and the playlist name present the clean
        // title.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Title (2026) {tvdb-466439}", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal("Title (2026)", plan.SeedTitle);
        Assert.Equal("Because You Watched Title (2026)", plan.PlaylistName);
    }

    [Fact]
    public void Plan_StripsTmdbAndImdbSuffixesAlongsideTvdb()
    {
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var tmdbSeed = Item(name: "Arrival {tmdb-329865}", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var imdbSeed = Item(name: "Shadow {imdb-tt0111161}", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"]);
        var comedyMatch = Item(name: "Comedy Match", genres: ["Comedy"]);
        var states = new[] { State(userId, (tmdbSeed.Id, Now.AddHours(-1)), (imdbSeed.Id, Now.AddHours(-2))) };

        // Input order scrambled: equal result counts tie on recency.
        var plans = Plan([imdbSeed, dramaMatch, tmdbSeed, comedyMatch], states);

        Assert.Equal(["Arrival", "Shadow"], plans.Select(plan => plan.SeedTitle));
        Assert.Equal(["Because You Watched Arrival", "Because You Watched Shadow"], plans.Select(plan => plan.PlaylistName));
    }

    [Fact]
    public void Plan_LeavesNamesWithoutTrailingProviderIdSuffixesUnchanged()
    {
        // Stripping is anchored at the end of the name and limited to
        // provider-ID markers: braced text elsewhere in the title is
        // preserved verbatim.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var plain = Item(name: "Dark Matter", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var embedded = Item(name: "Se7en {brave} {tvdb-1}", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (plain.Id, Now.AddHours(-1)), (embedded.Id, Now.AddHours(-2))) };

        var plans = Plan([embedded, plain, match], states);

        Assert.Equal(["Dark Matter", "Se7en {brave}"], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_SkipsSeedsWhoseNameIsOnlyAProviderIdSuffix()
    {
        // A name that is nothing but the suffix cleans to empty, exactly like
        // a nameless item: it cannot ground a playlist name.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var suffixOnly = Item(name: "{tvdb-466439}", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var named = Item(name: "Named", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (suffixOnly.Id, Now.AddHours(-1)), (named.Id, Now.AddHours(-2))) };

        var plans = Plan([suffixOnly, named, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal(named.Id, plan.SeedId);
    }

    [Fact]
    public void Plan_SkipsNamelessItemsWithNullNames()
    {
        // A Nameless Item — null name — is skipped on the planner's input
        // path: the run completes, and the item appears in no plan, neither
        // as a Seed nor as a member, even though it would otherwise qualify
        // (shared genre, rating above the bar).
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var nameless = Item(name: null!, genres: ["Drama"], communityRating: 8.0f, id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"], communityRating: 8.0f);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, nameless, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal(seed.Id, plan.SeedId);
        Assert.Equal([match.Id], plan.MemberIds);
        Assert.DoesNotContain(nameless.Id, plans.SelectMany(candidate => candidate.MemberIds));
        Assert.DoesNotContain(nameless.Id, plans.Select(candidate => candidate.SeedId));
    }

    [Fact]
    public void Plan_SkipsNamelessItemsWithWhitespaceOnlyNames()
    {
        // A Nameless Item with a whitespace-only name is skipped the same
        // way as a null name: it can never be a Seed, a member, or a
        // Qualifying Result — the run plans only the healthy items.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var nameless = Item(name: "   ", genres: ["Drama"], communityRating: 8.0f, id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"], communityRating: 8.0f);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, nameless, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal(seed.Id, plan.SeedId);
        Assert.Equal([match.Id], plan.MemberIds);
        Assert.DoesNotContain(nameless.Id, plans.SelectMany(candidate => candidate.MemberIds));
        Assert.DoesNotContain(nameless.Id, plans.Select(candidate => candidate.SeedId));
    }

    [Fact]
    public void Plan_SkipsNamelessItemsWhoseNameIsOnlyAProviderIdSuffix()
    {
        // A name that is nothing but a provider-ID suffix cleans to empty —
        // a Nameless Item like the other two flavours: skipped on the input
        // path, so no playlist is ever titled or membered by a bare
        // metadata marker.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var nameless = Item(name: "{tmdb-123}", genres: ["Drama"], communityRating: 8.0f, id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"], communityRating: 8.0f);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, nameless, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal(seed.Id, plan.SeedId);
        Assert.Equal([match.Id], plan.MemberIds);
        Assert.DoesNotContain(nameless.Id, plans.SelectMany(candidate => candidate.MemberIds));
        Assert.DoesNotContain(nameless.Id, plans.Select(candidate => candidate.SeedId));
    }

    [Fact]
    public void Plan_PlansOnlyTheNormallyNamedItemsOfAMixedBatch()
    {
        // A mixed batch of all three Nameless Item flavours beside healthy
        // items: only the normally-named items are planned, exactly as they
        // would be without the corrupted items — no behaviour change for
        // the healthy path. The whitespace-named item is also User-Watched
        // inside the window: it is skipped as a Seed candidate too.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var match = Item(name: "Match", genres: ["Drama"], communityRating: 8.0f, id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var nullNamed = Item(name: null!, genres: ["Drama"], communityRating: 8.0f, id: Guid.Parse("44444444-4444-4444-4444-444444444444"));
        var whitespaceNamed = Item(name: "   ", genres: ["Drama"], communityRating: 8.0f, id: Guid.Parse("55555555-5555-5555-5555-555555555555"));
        var suffixOnly = Item(name: "{tmdb-123}", genres: ["Drama"], communityRating: 8.0f, id: Guid.Parse("66666666-6666-6666-6666-666666666666"));
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1)), (whitespaceNamed.Id, Now.AddHours(-2))) };

        var plans = Plan([seed, nullNamed, whitespaceNamed, suffixOnly, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal(seed.Id, plan.SeedId);
        Assert.Equal([match.Id], plan.MemberIds);
        Assert.DoesNotContain(nullNamed.Id, plans.SelectMany(candidate => candidate.MemberIds));
        Assert.DoesNotContain(whitespaceNamed.Id, plans.SelectMany(candidate => candidate.MemberIds));
        Assert.DoesNotContain(suffixOnly.Id, plans.SelectMany(candidate => candidate.MemberIds));
        Assert.DoesNotContain(whitespaceNamed.Id, plans.Select(candidate => candidate.SeedId));
    }

    [Fact]
    public void Plan_ProducesNoPlanForANamelessSeed()
    {
        // A Nameless Item User-Watched inside the lookback window cannot
        // ground a playlist: no plan for it, while the healthy Seed beside
        // it is still planned — the blank-name guard on Seed selection is
        // reachable through the planner's public entry.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var namelessSeed = Item(name: null!, genres: ["Drama"], communityRating: 8.0f, id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var namedSeed = Item(name: "Named", genres: ["Comedy"], communityRating: 8.0f, id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"], communityRating: 8.0f);
        var comedyMatch = Item(name: "Comedy Match", genres: ["Comedy"], communityRating: 8.0f);
        var states = new[] { State(userId, (namelessSeed.Id, Now.AddHours(-1)), (namedSeed.Id, Now.AddHours(-2))) };

        var plans = Plan([namelessSeed, namedSeed, dramaMatch, comedyMatch], states);

        var plan = Assert.Single(plans);
        Assert.Equal(namedSeed.Id, plan.SeedId);
        Assert.DoesNotContain(namelessSeed.Id, plans.SelectMany(candidate => candidate.MemberIds));
        Assert.DoesNotContain(namelessSeed.Id, plans.Select(candidate => candidate.SeedId));
    }

    [Fact]
    public void Plan_AllowsAnItemToAppearInMultiplePlaylistsForTheSameUser()
    {
        // Each playlist is planned independently: an item similar to several
        // Seeds belongs to each of the user's Recommendation Collections.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seedA = Item(name: "Seed A", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var seedB = Item(name: "Seed B", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var shared = Item(name: "Shared", genres: ["Drama"]);
        var states = new[] { State(userId, (seedA.Id, Now.AddHours(-1)), (seedB.Id, Now.AddHours(-2))) };

        var plans = Plan([seedB, shared, seedA], states);

        Assert.Equal(2, plans.Count);
        Assert.All(plans, plan => Assert.Contains(shared.Id, plan.MemberIds));
        // Equal result counts tie on recency: the more recent Seed leads.
        Assert.Equal(seedA.Id, plans[0].SeedId);
        Assert.Equal(seedB.Id, plans[1].SeedId);
    }

    [Fact]
    public void Plan_IsStableAcrossRepeatedRuns()
    {
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var zebra = Item(name: "Zebra", genres: ["Drama"]);
        var apple = Item(name: "Apple", genres: ["Drama"]);
        var items = new List<ItemSnapshot> { seed, zebra, apple };
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var first = Plan(items, states);
        var second = Plan(items, states);

        // Compare content, not record identity: MemberIds are fresh lists each run.
        static IEnumerable<string> Shape(IReadOnlyList<RecommendationCollectionPlan> plans) =>
            plans.Select(plan => $"{plan.UserId}|{plan.SeedId}|{plan.SeedTitle}|{plan.PlaylistName}|{string.Join(",", plan.MemberIds)}");

        Assert.Equal(Shape(first), Shape(second));
    }

    [Fact]
    public void Plan_ProcessesUsersInUserIdOrder()
    {
        // Users are processed in user-id order whatever order the states
        // arrive in: the plan list groups by user, ascending by user id.
        var userLow = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var userHigh = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        var seedLow = Item(name: "Seed Low", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var seedHigh = Item(name: "Seed High", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var matchLow = Item(name: "Match Low", genres: ["Drama"]);
        var matchHigh = Item(name: "Match High", genres: ["Comedy"]);
        var states = new[]
        {
            // Deliberately reversed: the higher user id arrives first.
            State(userHigh, (seedHigh.Id, Now.AddHours(-1))),
            State(userLow, (seedLow.Id, Now.AddHours(-2))),
        };

        var plans = Plan([seedHigh, matchHigh, seedLow, matchLow], states);

        Assert.Equal([userLow, userHigh], plans.Select(plan => plan.UserId));
        Assert.Equal(seedLow.Id, plans[0].SeedId);
        Assert.Equal(seedHigh.Id, plans[1].SeedId);
    }

    /// <summary>
    /// Minimal recording <see cref="ILogger"/> for the planner's one logging
    /// event: captures the level and the formatted message, nothing else.
    /// </summary>
    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;
    }
}