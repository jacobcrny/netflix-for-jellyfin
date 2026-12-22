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
        IReadOnlyDictionary<Guid, string>? userNames = null) =>
        RecommendationPlanner.Plan(items, userStates, settings ?? Settings(), userNames ?? new Dictionary<Guid, string>(), Now);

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
        Assert.Equal("Because You Watched Dark Matter", plan.CollectionName);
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
    public void Plan_SameTitleSeedsSeparateCollectionsForDifferentUsers()
    {
        // The same User-Watched title seeds each user's own Recommendation
        // Collection: same seed, same collection name, but members drawn from
        // each user's own unwatched pool.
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
            Assert.Equal("Because You Watched Dark Matter", plan.CollectionName);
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

        RecommendationPlanner.Plan([seed, lowMatch, highItem], states, Settings(), new Dictionary<Guid, string>(), Now, logger);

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

        RecommendationPlanner.Plan([seed, match], states, Settings(), new Dictionary<Guid, string>(), Now, logger);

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

        RecommendationPlanner.Plan([seed, match], states, Settings(), new Dictionary<Guid, string>(), Now, logger);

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
        // id (the two "Same" items). Each Seed carries a distinct first genre
        // so the Genre Group walk keeps all four.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var recentZeta = Item(name: "Zeta", genres: ["Drama"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var olderAlpha = Item(name: "Alpha", genres: ["Comedy"], id: Guid.Parse("44444444-4444-4444-4444-444444444444"));
        var olderSameLow = Item(name: "Same", genres: ["Horror"], id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var olderSameHigh = Item(name: "Same", genres: ["Thriller"], id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var match = Item(name: "Match", genres: ["Drama", "Comedy", "Horror", "Thriller"]);
        var states = new[] { State(userId, (recentZeta.Id, Now.AddHours(-1)), (olderAlpha.Id, Now.AddHours(-2)), (olderSameLow.Id, Now.AddHours(-2)), (olderSameHigh.Id, Now.AddHours(-2))) };

        var plans = Plan([olderSameHigh, recentZeta, olderAlpha, match, olderSameLow], states);

        Assert.Equal(["Zeta", "Alpha", "Same"], plans.Select(plan => plan.SeedTitle));
        Assert.Equal(olderSameLow.Id, plans[2].SeedId);
    }

    [Fact]
    public void Plan_CapsDistinctGenresAtTheConfiguredCount()
    {
        // Every title has exactly one Qualifying Result: the counts tie, so the
        // recency tie-break decides — and the run still plans exactly SeedCount
        // plans, one per distinct Genre Group (each title carries its own genre).
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var items = Enumerable.Range(0, 4)
            .Select(i => Item(name: $"Title {i}", genres: [$"Genre {i}"]))
            .ToList();
        items.Add(Item(name: "Shared Match", genres: ["Genre 0", "Genre 1", "Genre 2", "Genre 3"]));
        var states = new[] { State(userId, items.Take(4).Select((item, i) => ((Guid, DateTime?))(item.Id, Now.AddHours(-i))).ToArray()) };

        var plans = Plan(items, states, Settings(seedCount: 2));

        Assert.Equal(["Title 0", "Title 1"], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_CapsDistinctGenresAtTheSharedMaxSeedCount()
    {
        // More User-Watched genres and a higher requested count than the shared
        // cap: a run plans exactly ConfigurationDefaults.MaxSeedCount distinct
        // Genre Groups per user — the same cap the settings page reflects for
        // its seeds input. Every title carries one Qualifying Result, so the
        // counts tie and recency decides the order the cap cuts.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var items = Enumerable.Range(0, ConfigurationDefaults.MaxSeedCount + 10)
            .Select(i => Item(name: $"Title {i}", genres: [$"Genre {i}"]))
            .ToList();
        items.Add(Item(name: "Shared Match", genres: Enumerable.Range(0, ConfigurationDefaults.MaxSeedCount + 10).Select(i => $"Genre {i}").ToArray()));
        var states = new[] { State(userId, items.Take(ConfigurationDefaults.MaxSeedCount + 10).Select((item, i) => ((Guid, DateTime?))(item.Id, Now.AddMinutes(-i))).ToArray()) };

        var plans = Plan(items, states, Settings(seedCount: ConfigurationDefaults.MaxSeedCount + 100));

        Assert.Equal(ConfigurationDefaults.MaxSeedCount, plans.Count);
    }

    [Fact]
    public void Plan_NeverMakesAGenrelessItemASeed()
    {
        // An item with no genres is never a Seed, however strongly it would
        // otherwise ground recommendations: the genre-less User-Watched item
        // shares a person with a pool item (similarity above zero), yet the
        // run plans only the genre-carrying Seed's Recommendation Collection.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var genreSeed = Item(name: "Genre Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var genrelessSeed = Item(name: "Genreless", genres: [], persons: ["Alice"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"]);
        var aliceMatch = Item(name: "Alice Match", genres: [], persons: ["Alice"]);
        var states = new[] { State(userId, (genreSeed.Id, Now.AddHours(-1)), (genrelessSeed.Id, Now.AddHours(-2))) };

        var plans = Plan([genreSeed, genrelessSeed, dramaMatch, aliceMatch], states);

        var plan = Assert.Single(plans);
        Assert.Equal(genreSeed.Id, plan.SeedId);
        Assert.DoesNotContain(genrelessSeed.Id, plans.Select(candidate => candidate.SeedId));
    }

    [Fact]
    public void Plan_CollapsesSeedsSharingAGenreToTheBestRankedRepresentative()
    {
        // Several User-Watched items share one first genre — "Drama",
        // "drama", and "DRAMA" are the same Genre Group (case-insensitive) —
        // so exactly one plan survives, represented by the group's
        // best-ranked Seed. All three ground the same Qualifying Results, so
        // the count ties and the recency tie-break puts Rich Drama first.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var richSeed = Item(name: "Rich Drama", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var middlingSeed = Item(name: "Middling Drama", genres: ["drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var poorSeed = Item(name: "Poor Drama", genres: ["DRAMA"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var richMatchA = Item(name: "Rich Match A", genres: ["Drama"]);
        var richMatchB = Item(name: "Rich Match B", genres: ["Drama"]);
        var poorMatch = Item(name: "Poor Match", genres: ["Drama"]);
        var states = new[]
        {
            State(userId, (richSeed.Id, Now.AddHours(-1)), (middlingSeed.Id, Now.AddDays(-2)), (poorSeed.Id, Now.AddDays(-3))),
        };

        var plans = Plan([poorSeed, poorMatch, middlingSeed, richMatchB, richSeed, richMatchA], states);

        var plan = Assert.Single(plans);
        Assert.Equal(richSeed.Id, plan.SeedId);
        Assert.Equal("Rich Drama", plan.SeedTitle);
        // Rich Drama grounds all three Drama matches; equal scores fall to
        // name, then id.
        Assert.Equal([poorMatch.Id, richMatchA.Id, richMatchB.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_TakesTheFirstSeedOfEachNewGenreStoppingAtSeedCount()
    {
        // The walk takes the first Seed of each new genre in ranked order and
        // stops at SeedCount distinct genres: with SeedCount 2 the run plans
        // the Drama representative and the Comedy representative, while the
        // second Drama Seed and the Horror Seed are never planned — the
        // second Drama Seed loses the walk, the Horror Seed loses the stop.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var dramaRich = Item(name: "Drama Rich", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var dramaPoor = Item(name: "Drama Poor", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var comedy = Item(name: "Comedy", genres: ["Comedy"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var horror = Item(name: "Horror", genres: ["Horror"], id: Guid.Parse("44444444-4444-4444-4444-444444444444"));
        var dramaMatchA = Item(name: "Drama Match A", genres: ["Drama"]);
        var dramaMatchB = Item(name: "Drama Match B", genres: ["Drama"]);
        var comedyMatch = Item(name: "Comedy Match", genres: ["Comedy"]);
        var horrorMatch = Item(name: "Horror Match", genres: ["Horror"]);
        var states = new[]
        {
            State(userId, (dramaRich.Id, Now.AddHours(-1)), (dramaPoor.Id, Now.AddHours(-2)), (comedy.Id, Now.AddDays(-1)), (horror.Id, Now.AddDays(-2))),
        };

        var plans = Plan([horror, horrorMatch, comedy, comedyMatch, dramaPoor, dramaMatchB, dramaRich, dramaMatchA], states, Settings(seedCount: 2));

        // Ranked order: the two Drama seeds tie on two results each, with
        // recency putting Drama Rich first; Comedy (one result, more recent)
        // then ranks ahead of Horror.
        Assert.Equal(["Drama Rich", "Comedy"], plans.Select(plan => plan.SeedTitle));
        Assert.DoesNotContain(dramaPoor.Id, plans.Select(plan => plan.SeedId));
        Assert.DoesNotContain(horror.Id, plans.Select(plan => plan.SeedId));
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
        // Two versions of the same title share one Recommendation Collection
        // name: the dedup keeps the best-ranked version — most Qualifying
        // Results first, with recency only as the tie-break (case-insensitive).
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
        Assert.Equal("Because You Watched hamlet", plan.CollectionName);
    }

    [Fact]
    public void Plan_DeduplicatesSeedsByCleanedNameKeepingTheMostRecent()
    {
        // A raw and a cleaned variant of one title share one Recommendation
        // Collection name: the dedup key is the cleaned name, so the two never
        // plan duplicate Collections. Both carry one Qualifying Result, so the
        // recency tie-break decides the winner.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var rawVariant = Item(name: "Hamlet {tvdb-111}", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var cleanVariant = Item(name: "Hamlet", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (rawVariant.Id, Now.AddDays(-5)), (cleanVariant.Id, Now.AddHours(-1))) };

        var plans = Plan([rawVariant, cleanVariant, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal(cleanVariant.Id, plan.SeedId);
        Assert.Equal("Hamlet", plan.SeedTitle);
        Assert.Equal("Because You Watched Hamlet", plan.CollectionName);
    }

    [Fact]
    public void Plan_ProducesNoPlanForASeedWithoutQualifyingResults()
    {
        // A Recommendation Collection must be grounded in its Seed: pool items
        // sharing neither a genre nor a person never make the Collection, even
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
        // candidate is dropped — a Recommendation Collection must be grounded
        // in its Seed.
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
        // Shared cast/crew is a signal on its own: with no genre overlap
        // between the Seed and its candidates, two shared persons outrank one,
        // and a non-shared person grounds nothing. The Seed itself carries a
        // genre — a genre-less item is never a Seed.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], persons: ["Alice", "Bob"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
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
    public void Plan_CapsMembersAtTheRecommendationMemberCap()
    {
        // The planner's own constant, RecommendationMemberCap = 8, cuts the
        // ranked members regardless of any setting: the first eight by rank
        // survive, the rest are dropped. The shared "Max items per category"
        // setting governs Managed Collections only and never reaches here.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var candidates = Enumerable.Range(0, 10)
            .Select(i => Item(name: $"Candidate {i:D2}", genres: ["Drama"]))
            .ToList();
        var items = new List<ItemSnapshot> { seed };
        items.AddRange(candidates);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan(items, states);

        var plan = Assert.Single(plans);
        Assert.Equal(8, plan.MemberIds.Count);
        Assert.Equal([candidates[0].Id, candidates[1].Id, candidates[2].Id, candidates[3].Id, candidates[4].Id, candidates[5].Id, candidates[6].Id, candidates[7].Id], plan.MemberIds);
        Assert.DoesNotContain(candidates[8].Id, plan.MemberIds);
        Assert.DoesNotContain(candidates[9].Id, plan.MemberIds);
    }

    [Fact]
    public void Plan_NamesPlansWithTheUsersDisplayNamePrefix()
    {
        // The plan name is "{User} — Because You Watched {SeedTitle}" with an
        // em dash, composed from the user-id → display-name map the task
        // delivers.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Dark Matter", genres: ["Drama"], id: Guid.Parse("77777777-7777-7777-7777-777777777777"));
        var match = Item(name: "Recommendation", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-3))) };

        var plans = Plan([seed, match], states, userNames: new Dictionary<Guid, string> { [userId] = "Alice" });

        var plan = Assert.Single(plans);
        Assert.Equal("Dark Matter", plan.SeedTitle);
        Assert.Equal("Alice \u2014 Because You Watched Dark Matter", plan.CollectionName);
    }

    [Fact]
    public void Plan_FallsBackToTheUnprefixedNameWhenTheDisplayNameIsMissing()
    {
        // A user missing from the name map — or carrying a null or
        // whitespace-only display name — gets the unprefixed fallback
        // "Because You Watched {SeedTitle}": the plan still carries the
        // Seed's name, never an empty or dangling prefix.
        var userAbsent = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var userBlank = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var seed = Item(name: "Dark Matter", genres: ["Drama"], id: Guid.Parse("77777777-7777-7777-7777-777777777777"));
        var match = Item(name: "Recommendation", genres: ["Drama"]);
        var states = new[] { State(userAbsent, (seed.Id, Now.AddHours(-1))), State(userBlank, (seed.Id, Now.AddHours(-2))) };
        var userNames = new Dictionary<Guid, string> { [userBlank] = "   " };

        var plans = Plan([seed, match], states, userNames: userNames);

        Assert.Equal(2, plans.Count);
        Assert.All(plans, plan => Assert.Equal("Because You Watched Dark Matter", plan.CollectionName));
    }

    [Fact]
    public void RecommendationCollectionName_FormatsTheExactNameRule()
    {
        // The shared formatter's rule, tested directly: the username prefix
        // joined by an em dash (U+2014), and the prefix omitted — leaving the
        // legacy "Because You Watched {SeedTitle}" — when the display name is
        // null, empty, or whitespace-only. Surrounding whitespace on a real
        // display name is trimmed.
        Assert.Equal("Alice \u2014 Because You Watched Dark Matter", ProvenanceSource.RecommendationCollectionName("Alice", "Dark Matter"));
        Assert.Equal("Alice \u2014 Because You Watched Dark Matter", ProvenanceSource.RecommendationCollectionName("  Alice  ", "Dark Matter"));
        Assert.Equal("Because You Watched Dark Matter", ProvenanceSource.RecommendationCollectionName(null, "Dark Matter"));
        Assert.Equal("Because You Watched Dark Matter", ProvenanceSource.RecommendationCollectionName("", "Dark Matter"));
        Assert.Equal("Because You Watched Dark Matter", ProvenanceSource.RecommendationCollectionName("   ", "Dark Matter"));
    }

    [Fact]
    public void Plan_StripsProviderIdSuffixesFromSeedAndCollectionNames()
    {
        // Jellyfin appends provider-metadata suffixes like "{tvdb-…}" to some
        // item names; the Seed title and the Collection name present the clean
        // title.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seed = Item(name: "Title (2026) {tvdb-466439}", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var match = Item(name: "Match", genres: ["Drama"]);
        var states = new[] { State(userId, (seed.Id, Now.AddHours(-1))) };

        var plans = Plan([seed, match], states);

        var plan = Assert.Single(plans);
        Assert.Equal("Title (2026)", plan.SeedTitle);
        Assert.Equal("Because You Watched Title (2026)", plan.CollectionName);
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
        Assert.Equal(["Because You Watched Arrival", "Because You Watched Shadow"], plans.Select(plan => plan.CollectionName));
    }

    [Fact]
    public void Plan_LeavesNamesWithoutTrailingProviderIdSuffixesUnchanged()
    {
        // Stripping is anchored at the end of the name and limited to
        // provider-ID markers: braced text elsewhere in the title is
        // preserved verbatim.
        // The two Seeds sit in different Genre Groups (Drama and Comedy), so
        // both survive the walk and each presents its cleaned name.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var plain = Item(name: "Dark Matter", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var embedded = Item(name: "Se7en {brave} {tvdb-1}", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"]);
        var comedyMatch = Item(name: "Comedy Match", genres: ["Comedy"]);
        var states = new[] { State(userId, (plain.Id, Now.AddHours(-1)), (embedded.Id, Now.AddHours(-2))) };

        var plans = Plan([embedded, plain, dramaMatch, comedyMatch], states);

        Assert.Equal(["Dark Matter", "Se7en {brave}"], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_SkipsSeedsWhoseNameIsOnlyAProviderIdSuffix()
    {
        // A name that is nothing but the suffix cleans to empty, exactly like
        // a nameless item: it cannot ground a Recommendation Collection name.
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
        // path, so no Recommendation Collection is ever titled or membered by
        // a bare metadata marker.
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
        // ground a Recommendation Collection: no plan for it, while the
        // healthy Seed beside it is still planned — the blank-name guard on
        // Seed selection is reachable through the planner's public entry.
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
    public void Plan_AllowsAnItemToAppearInMultipleRecommendationCollectionsForTheSameUser()
    {
        // Each Recommendation Collection is planned independently: an item
        // similar to several Seeds belongs to each of the user's Recommendation
        // Collections.
        // The two Seeds sit in different Genre Groups (Drama and Comedy), so
        // both survive the walk; the shared item grounds both plans.
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var seedA = Item(name: "Seed A", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var seedB = Item(name: "Seed B", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var shared = Item(name: "Shared", genres: ["Drama", "Comedy"]);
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
            plans.Select(plan => $"{plan.UserId}|{plan.SeedId}|{plan.SeedTitle}|{plan.CollectionName}|{string.Join(",", plan.MemberIds)}");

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
