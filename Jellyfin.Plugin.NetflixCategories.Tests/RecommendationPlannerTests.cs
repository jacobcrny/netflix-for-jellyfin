using Jellyfin.Plugin.NetflixCategories.Engine;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the Recommendation Collections planner: snapshots
/// + settings in, plans out. Covers Seed selection (quality ranking, lookback
/// window, N cap), the Qualifying Result rating bar and its library-wide valve
/// (including its Information-level waiver log), similarity ranking (genre-only,
/// person-only, combined, tie-breaks), exclusions (Watched items, all Seeds),
/// the member cap, and the global toggle. No Jellyfin types or mocks are
/// involved.
/// </summary>
public class RecommendationPlannerTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);

    private static ItemSnapshot Item(
        string name = "",
        string[]? genres = null,
        string[]? persons = null,
        bool watched = false,
        DateTime? lastPlayed = null,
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
            watched,
            lastPlayed,
            persons);

    private static RecommendationSettings Settings(
        bool enabled = true,
        int seedCount = 5,
        int lookbackDays = 30) => new(enabled, seedCount, lookbackDays);

    private static IReadOnlyList<RecommendationCollectionPlan> Plan(
        IEnumerable<ItemSnapshot> items,
        RecommendationSettings? settings = null,
        int maxItems = 500) =>
        RecommendationPlanner.Plan(items, settings ?? Settings(), maxItems, Now);

    [Fact]
    public void Plan_RanksSeedsByQualifyingResultCountRatherThanRecency()
    {
        // Quality beats recency: an older Watched item with more Qualifying
        // Results wins the Seed slot over a more recently Watched one with fewer.
        var rich = Item(name: "Rich", genres: ["Drama"], watched: true, lastPlayed: Now.AddDays(-3));
        var poor = Item(name: "Poor", genres: ["Comedy"], watched: true, lastPlayed: Now.AddHours(-1));
        var richMatchA = Item(name: "Rich Match A", genres: ["Drama"]);
        var richMatchB = Item(name: "Rich Match B", genres: ["Drama"]);
        var poorMatch = Item(name: "Poor Match", genres: ["Comedy"]);

        // Input order is deliberately scrambled: the planner ranks by result count.
        var plans = Plan([poorMatch, poor, richMatchB, rich, richMatchA]);

        Assert.Equal([rich.Name, poor.Name], plans.Select(plan => plan.SeedTitle));
        Assert.All(plans, plan => Assert.NotEmpty(plan.MemberIds));
    }

    [Fact]
    public void Plan_CapsSeedsAtTheConfiguredCount()
    {
        // Every title has exactly one Qualifying Result: the counts tie, so the
        // recency tie-break decides — and the run still plans exactly SeedCount.
        var items = Enumerable.Range(0, 4)
            .Select(i => Item(name: $"Title {i}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-i)))
            .ToList();
        items.Add(Item(name: "Shared Match", genres: ["Drama"]));

        var plans = Plan(items, Settings(seedCount: 2));

        Assert.Equal(["Title 0", "Title 1"], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_CapsSeedsAtTheSharedMaxSeedCount()
    {
        // More Watched items and a higher requested count than the shared cap:
        // a run plans exactly ConfigurationDefaults.MaxSeedCount Recommendations —
        // the same cap the settings page reflects for its seeds input. Every
        // title carries one Qualifying Result, so the count ties and recency
        // decides the order the cap cuts.
        var items = Enumerable.Range(0, ConfigurationDefaults.MaxSeedCount + 10)
            .Select(i => Item(name: $"Title {i}", genres: ["Drama"], watched: true, lastPlayed: Now.AddMinutes(-i)))
            .ToList();
        items.Add(Item(name: "Shared Match", genres: ["Drama"]));

        var plans = Plan(items, Settings(seedCount: ConfigurationDefaults.MaxSeedCount + 100));

        Assert.Equal(ConfigurationDefaults.MaxSeedCount, plans.Count);
    }

    [Fact]
    public void Plan_SelectsOnlyWatchedItemsWithinTheLookbackWindow()
    {
        var recent = Item(name: "Recent", genres: ["Drama"], watched: true, lastPlayed: Now.AddDays(-2));
        var agedOut = Item(name: "Aged Out", genres: ["Drama"], watched: true, lastPlayed: Now.AddDays(-31));
        var unwatchedRecent = Item(name: "Unwatched", genres: ["Drama"], lastPlayed: Now.AddHours(-1));

        var plans = Plan([agedOut, unwatchedRecent, recent], Settings(lookbackDays: 30));

        Assert.Equal([recent.Name], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_TreatsTheLookbackWindowEdgeAsInclusive()
    {
        var atEdge = Item(name: "At Edge", genres: ["Drama"], watched: true, lastPlayed: Now.AddDays(-30));
        var justOutside = Item(name: "Just Outside", genres: ["Drama"], watched: true, lastPlayed: Now.AddDays(-30).AddMinutes(-1));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([justOutside, atEdge, match], Settings(lookbackDays: 30));

        Assert.Equal([atEdge.Name], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_SkipsWatchedItemsWithoutALastPlayedTimestamp()
    {
        // A Watched item with no last-played timestamp cannot be recency-ranked,
        // so it never grounds a Recommendation Collection.
        var playedNoDate = Item(name: "Played No Date", genres: ["Drama"], watched: true, lastPlayed: null);
        var dated = Item(name: "Dated", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([playedNoDate, dated, match]);

        Assert.Equal([dated.Name], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_SkipsSeedsWithoutAName()
    {
        // A nameless item cannot ground a "Because You Watched {Title}" name.
        var nameless = Item(name: "   ", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var named = Item(name: "Named", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-2));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([nameless, named, match]);

        Assert.Equal([named.Name], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_DeduplicatesSeedsByNameKeepingTheBestRanked()
    {
        // Two versions of the same title share one collection name: the dedup
        // keeps the best-ranked version — most Qualifying Results first, with
        // recency only as the tie-break (case-insensitive).
        var weakerNewer = Item(name: "Hamlet", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1), id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var strongerOlder = Item(name: "hamlet", genres: ["Drama", "Action"], watched: true, lastPlayed: Now.AddDays(-5), id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"]);
        var actionMatch = Item(name: "Action Match", genres: ["Action"]);

        var plans = Plan([weakerNewer, strongerOlder, dramaMatch, actionMatch]);

        var plan = Assert.Single(plans);
        Assert.Equal(strongerOlder.Id, plan.SeedId);
        Assert.Equal("hamlet", plan.SeedTitle);
        Assert.Equal("Because You Watched hamlet", plan.CollectionName);
    }

    [Fact]
    public void Plan_BreaksSeedTiesDeterministicallyByRecencyThenNameThenId()
    {
        // Equal Qualifying Result counts fall to last-played recency (the most
        // recent "Zeta" leads despite losing on name), then to name, then to id
        // (the two "Same" items).
        var recentZeta = Item(name: "Zeta", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1), id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var olderAlpha = Item(name: "Alpha", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-2), id: Guid.Parse("44444444-4444-4444-4444-444444444444"));
        var olderSameLow = Item(name: "Same", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-2), id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var olderSameHigh = Item(name: "Same", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-2), id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([olderSameHigh, recentZeta, olderAlpha, match, olderSameLow]);

        Assert.Equal(["Zeta", "Alpha", "Same"], plans.Select(plan => plan.SeedTitle));
        Assert.Equal(olderSameLow.Id, plans[2].SeedId);
    }

    [Fact]
    public void Plan_RanksMembersByGenreOverlap()
    {
        var seed = Item(name: "Seed", genres: ["Action", "Sci-Fi"], watched: true, lastPlayed: Now.AddHours(-1));
        var twoGenres = Item(name: "Two", genres: ["Action", "Sci-Fi", "Drama"]);
        var oneGenre = Item(name: "One", genres: ["Action"]);
        var noOverlap = Item(name: "None", genres: ["Comedy"]);

        var plans = Plan([seed, twoGenres, oneGenre, noOverlap]);

        var plan = Assert.Single(plans);
        Assert.Equal([twoGenres.Id, oneGenre.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_RanksMembersBySharedPersonAlone()
    {
        var seed = Item(name: "Seed", persons: ["Alice", "Bob"], watched: true, lastPlayed: Now.AddHours(-1));
        var twoShared = Item(name: "Two", persons: ["Alice", "Bob"]);
        var oneShared = Item(name: "One", persons: ["Bob"]);
        var noneShared = Item(name: "None", persons: ["Carol"]);

        var plans = Plan([seed, twoShared, oneShared, noneShared]);

        var plan = Assert.Single(plans);
        Assert.Equal([twoShared.Id, oneShared.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_WeightsGenreOverlapAbovePersonOverlap()
    {
        // Scores pin the weights (genre = 3, person = 2): one genre + one person
        // = 5 beats two persons = 4 beats one genre = 3.
        var seed = Item(name: "Seed", genres: ["Drama"], persons: ["Alice", "Bob"], watched: true, lastPlayed: Now.AddHours(-1));
        var genreAndPerson = Item(name: "GP", genres: ["Drama"], persons: ["Alice"]);
        var twoPersons = Item(name: "PP", persons: ["Alice", "Bob"]);
        var oneGenre = Item(name: "OG", genres: ["Drama"]);

        var plans = Plan([seed, genreAndPerson, twoPersons, oneGenre]);

        var plan = Assert.Single(plans);
        Assert.Equal([genreAndPerson.Id, twoPersons.Id, oneGenre.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_MatchesGenresAndPersonsCaseInsensitively()
    {
        var seed = Item(name: "Seed", genres: ["action"], persons: ["Jane Doe"], watched: true, lastPlayed: Now.AddHours(-1));
        var candidate = Item(name: "Candidate", genres: ["Action"], persons: ["jane doe"]);

        var plans = Plan([seed, candidate]);

        var plan = Assert.Single(plans);
        Assert.Equal([candidate.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_ProducesNoPlanForASeedWithoutQualifyingResults()
    {
        // A Recommendation Collection must be grounded in its Seed: unwatched items
        // sharing neither a genre nor a person never make the collection, even with
        // cap room left — and a Seed left with zero Qualifying Results is never
        // planned at all, so no empty member list can escape the planner.
        var seed = Item(name: "Seed", genres: ["Horror"], persons: ["Alice"], watched: true, lastPlayed: Now.AddHours(-1));
        var unrelated = Item(name: "Unrelated", genres: ["Comedy"], persons: ["Bob"]);

        var plans = Plan([seed, unrelated]);

        Assert.Empty(plans);
    }

    [Fact]
    public void Plan_ExcludesMembersRatedBelowTheBar()
    {
        // With the bar active (the library holds unwatched 8.0 items), a
        // Qualifying Result needs similarity AND community rating ≥ 7.0:
        // 8.0 and 7.0 make the collection, 6.9 and unrated do not.
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var eight = Item(name: "Eight", genres: ["Drama"], communityRating: 8.0f);
        var seven = Item(name: "Seven", genres: ["Drama"], communityRating: 7.0f);
        var sixPointNine = Item(name: "Six Point Nine", genres: ["Drama"], communityRating: 6.9f);
        var unrated = Item(name: "Unrated", genres: ["Drama"]);

        var plans = Plan([seed, eight, seven, sixPointNine, unrated]);

        var plan = Assert.Single(plans);
        Assert.Equal([eight.Id, seven.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_WaivesTheRatingBarWhenNoUnwatchedItemIsHighlyRated()
    {
        // The library-wide valve: no unwatched item in the library reaches
        // 7.0, so the rating requirement is waived for the run — similarity
        // alone decides membership, 6.9 and unrated alike.
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var sixPointNine = Item(name: "Six Point Nine", genres: ["Drama"], communityRating: 6.9f);
        var unrated = Item(name: "Unrated", genres: ["Drama"]);

        var plans = Plan([seed, sixPointNine, unrated]);

        var plan = Assert.Single(plans);
        Assert.Equal([sixPointNine.Id, unrated.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_KeepsTheRatingBarWhenAnyUnwatchedItemIsHighlyRated()
    {
        // The valve is library-wide, not per-Seed: an unrelated unwatched 8.0
        // keeps the bar active, so a Seed whose only match is rated below the
        // bar grounds no Qualifying Result and is never planned.
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var sixPointNine = Item(name: "Six Point Nine", genres: ["Drama"], communityRating: 6.9f);
        var unrelated = Item(name: "Unrelated", genres: ["Comedy"], communityRating: 8.0f);

        var plans = Plan([seed, sixPointNine, unrelated]);

        Assert.Empty(plans);
    }

    [Fact]
    public void Plan_LogsAtInformationWhenTheRatingBarIsWaived()
    {
        // The valve is operator-visible: when no unwatched item in the library
        // reaches 7.0, the run waives the rating requirement library-wide and
        // records that at Information level.
        var logger = new RecordingLogger();
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var unrated = Item(name: "Unrated", genres: ["Drama"]);

        RecommendationPlanner.Plan([seed, unrated], Settings(), 500, Now, logger);

        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Information);
    }

    [Fact]
    public void Plan_StaysQuietWhenTheRatingBarIsActive()
    {
        // The waiver is the planner's only logging event: with the bar active,
        // the run is silent.
        var logger = new RecordingLogger();
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var match = Item(name: "Match", genres: ["Drama"], communityRating: 8.0f);

        RecommendationPlanner.Plan([seed, match], Settings(), 500, Now, logger);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void Plan_BreaksMemberTiesByNameThenId()
    {
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var zebra = Item(name: "Zebra", genres: ["Drama"], id: Guid.Parse("55555555-5555-5555-5555-555555555555"));
        var apple = Item(name: "Apple", genres: ["Drama"], id: Guid.Parse("66666666-6666-6666-6666-666666666666"));
        var sameNameLow = Item(name: "Same", genres: ["Drama"], id: Guid.Parse("00000000-0000-0000-0000-000000000003"));
        var sameNameHigh = Item(name: "Same", genres: ["Drama"], id: Guid.Parse("00000000-0000-0000-0000-000000000004"));

        var plans = Plan([seed, zebra, apple, sameNameHigh, sameNameLow]);

        var plan = Assert.Single(plans);
        Assert.Equal([apple.Id, sameNameLow.Id, sameNameHigh.Id, zebra.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_ExcludesWatchedItemsFromMembers()
    {
        // Watched but not a Seed (aged out of the window): still excluded — the
        // Recommendation Collection only ever contains unwatched candidates.
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var watchedAgedOut = Item(name: "Watched", genres: ["Drama"], watched: true, lastPlayed: Now.AddDays(-60));
        var unwatched = Item(name: "Unwatched", genres: ["Drama"]);

        var plans = Plan([seed, watchedAgedOut, unwatched]);

        var plan = Assert.Single(plans);
        Assert.Equal([unwatched.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_ExcludesAllSeedsFromEveryCollection()
    {
        // Seeds never appear in any Recommendation Collection — not their own, not
        // another Seed's — even when they would score highly against each other.
        var seedA = Item(name: "Seed A", genres: ["Drama"], persons: ["Alice"], watched: true, lastPlayed: Now.AddHours(-1));
        var seedB = Item(name: "Seed B", genres: ["Drama"], persons: ["Alice"], watched: true, lastPlayed: Now.AddHours(-2));
        var candidate = Item(name: "Candidate", genres: ["Drama"], persons: ["Alice"]);

        var plans = Plan([seedA, seedB, candidate]);

        Assert.Equal(2, plans.Count);
        Assert.All(plans, plan =>
        {
            Assert.DoesNotContain(seedA.Id, plan.MemberIds);
            Assert.DoesNotContain(seedB.Id, plan.MemberIds);
            Assert.Equal([candidate.Id], plan.MemberIds);
        });
    }

    [Fact]
    public void Plan_CapsMembersAtMaxItemsPerCategory()
    {
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var candidates = Enumerable.Range(0, 10)
            .Select(i => Item(name: $"Candidate {i:D2}", genres: ["Drama"]))
            .ToList();
        var items = new List<ItemSnapshot> { seed };
        items.AddRange(candidates);

        var plans = Plan(items, maxItems: 3);

        var plan = Assert.Single(plans);
        Assert.Equal([candidates[0].Id, candidates[1].Id, candidates[2].Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_TreatsMaxItemsBelowOneAsOne()
    {
        // Same clamping policy as the Category Engine: a cap below one behaves as one.
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var first = Item(name: "First", genres: ["Drama"]);
        var second = Item(name: "Second", genres: ["Drama"]);

        var plans = Plan([seed, first, second], maxItems: 0);

        var plan = Assert.Single(plans);
        Assert.Equal([first.Id], plan.MemberIds);
    }

    [Fact]
    public void Plan_CapsMembersAtFiveHundred()
    {
        // The shared member cap, same rule as the Category Engine: a requested
        // cap above 500 behaves as 500.
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var candidates = Enumerable.Range(0, 501)
            .Select(i => Item(name: $"Candidate {i:D3}", genres: ["Drama"]))
            .ToList();
        var items = new List<ItemSnapshot> { seed };
        items.AddRange(candidates);

        var plans = Plan(items, maxItems: 1000);

        var plan = Assert.Single(plans);
        Assert.Equal(500, plan.MemberIds.Count);
        Assert.Equal(candidates[0].Id, plan.MemberIds[0]);
        Assert.DoesNotContain(candidates[500].Id, plan.MemberIds);
    }

    [Fact]
    public void Plan_ProducesAnEmptyPlanWhenDisabled()
    {
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var candidate = Item(name: "Candidate", genres: ["Drama"]);

        var plans = Plan([seed, candidate], Settings(enabled: false));

        Assert.Empty(plans);
    }

    [Fact]
    public void Plan_NamesCollectionsBecauseYouWatchedWithoutPrefix()
    {
        var played = Now.AddHours(-3);
        var seed = Item(name: "Dark Matter", genres: ["Drama"], watched: true, lastPlayed: played, id: Guid.Parse("77777777-7777-7777-7777-777777777777"));
        var match = Item(name: "Recommendation", genres: ["Drama"]);

        var plans = Plan([seed, match]);

        var plan = Assert.Single(plans);
        Assert.Equal(seed.Id, plan.SeedId);
        Assert.Equal("Dark Matter", plan.SeedTitle);
        Assert.Equal("Because You Watched Dark Matter", plan.CollectionName);
    }

    [Fact]
    public void Plan_StripsProviderIdSuffixesFromSeedAndCollectionNames()
    {
        // Jellyfin appends provider-metadata suffixes like "{tvdb-…}" to some item
        // names; the Recommendation Collection name must present the clean title.
        var seed = Item(name: "Title (2026) {tvdb-466439}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([seed, match]);

        var plan = Assert.Single(plans);
        Assert.Equal("Title (2026)", plan.SeedTitle);
        Assert.Equal("Because You Watched Title (2026)", plan.CollectionName);
    }

    [Fact]
    public void Plan_DeduplicatesSeedsByCleanedNameKeepingTheMostRecent()
    {
        // A raw and a cleaned variant of one title share one collection name: the
        // dedup key is the cleaned name, so the two never plan duplicate
        // collections. Both carry one Qualifying Result, so the recency
        // tie-break decides the winner.
        var rawVariant = Item(name: "Hamlet {tvdb-111}", genres: ["Drama"], watched: true, lastPlayed: Now.AddDays(-5), id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var cleanVariant = Item(name: "Hamlet", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1), id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([rawVariant, cleanVariant, match]);

        var plan = Assert.Single(plans);
        Assert.Equal(cleanVariant.Id, plan.SeedId);
        Assert.Equal("Hamlet", plan.SeedTitle);
        Assert.Equal("Because You Watched Hamlet", plan.CollectionName);
    }

    [Fact]
    public void Plan_StripsTmdbAndImdbSuffixesAlongsideTvdb()
    {
        var tmdbSeed = Item(name: "Arrival {tmdb-329865}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var imdbSeed = Item(name: "Shadow {imdb-tt0111161}", genres: ["Comedy"], watched: true, lastPlayed: Now.AddHours(-2));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"]);
        var comedyMatch = Item(name: "Comedy Match", genres: ["Comedy"]);

        var plans = Plan([tmdbSeed, imdbSeed, dramaMatch, comedyMatch]);

        Assert.Equal(["Arrival", "Shadow"], plans.Select(plan => plan.SeedTitle));
        Assert.Equal(["Because You Watched Arrival", "Because You Watched Shadow"], plans.Select(plan => plan.CollectionName));
    }

    [Fact]
    public void Plan_ExtractsTheTvdbProviderIdFromTheRawSeedName()
    {
        // Extraction is the inverse of the suffix strip: the normalized provider
        // token "{tvdb-466439}" is carried on the plan so the adapter can resolve
        // an external poster for the Seed even after the item is gone from the
        // library. The collection name still carries the clean title.
        var seed = Item(name: "Title (2026) {tvdb-466439}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([seed, match]);

        var plan = Assert.Single(plans);
        Assert.Equal("Title (2026)", plan.SeedTitle);
        Assert.Equal(new ProviderId(ProviderKind.Tvdb, "466439"), plan.ProviderId);
    }

    [Fact]
    public void Plan_ExtractsTmdbAndImdbProviderIdsAlongsideTvdb()
    {
        var tmdbSeed = Item(name: "Arrival {tmdb-329865}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var imdbSeed = Item(name: "Shadow {imdb-tt0111161}", genres: ["Comedy"], watched: true, lastPlayed: Now.AddHours(-2));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"]);
        var comedyMatch = Item(name: "Comedy Match", genres: ["Comedy"]);

        var plans = Plan([tmdbSeed, imdbSeed, dramaMatch, comedyMatch]);

        Assert.Equal(
            [new ProviderId(ProviderKind.Tmdb, "329865"), new ProviderId(ProviderKind.Imdb, "tt0111161")],
            plans.Select(plan => plan.ProviderId));
    }

    [Fact]
    public void Plan_NormalizesTheProviderIdToken()
    {
        // The token is normalized: whitespace inside the marker is trimmed and
        // the provider is lower-cased, so {tvdb - 466439} stores as tvdb-466439.
        var seed = Item(name: "Title {tvdb - 466439}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([seed, match]);

        var plan = Assert.Single(plans);
        Assert.Equal("Title", plan.SeedTitle);
        Assert.Equal(new ProviderId(ProviderKind.Tvdb, "466439"), plan.ProviderId);
    }

    [Fact]
    public void Plan_ExtractsTheFirstProviderIdWhenMarkersAreStacked()
    {
        // Adjacent stacked markers strip together; the first marker's token is the
        // one kept. (Markers separated by whitespace are not a trailing suffix the
        // strip pass removes, so they are not extraction candidates either.)
        var seed = Item(name: "Title {tmdb-329865}{tvdb-466439}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([seed, match]);

        var plan = Assert.Single(plans);
        Assert.Equal("Title", plan.SeedTitle);
        Assert.Equal(new ProviderId(ProviderKind.Tmdb, "329865"), plan.ProviderId);
    }

    [Fact]
    public void Plan_LeavesProviderIdNullWhenTheNameCarriesNoSuffix()
    {
        // No trailing provider-ID marker → no provider id; braced text elsewhere
        // in the title is not a provider marker either.
        var plain = Item(name: "Dark Matter", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var embedded = Item(name: "Se7en {brave}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-2));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([plain, embedded, match]);

        Assert.Equal(2, plans.Count);
        Assert.All(plans, plan => Assert.Null(plan.ProviderId));
    }

    [Fact]
    public void Plan_LeavesNamesWithoutTrailingProviderIdSuffixesUnchanged()
    {
        // Stripping is anchored at the end of the name and limited to provider-ID
        // markers: braced text elsewhere in the title is preserved verbatim.
        var plain = Item(name: "Dark Matter", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var embedded = Item(name: "Se7en {brave} {tvdb-1}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-2));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([plain, embedded, match]);

        Assert.Equal(["Dark Matter", "Se7en {brave}"], plans.Select(plan => plan.SeedTitle));
    }

    [Fact]
    public void Plan_SkipsSeedsWhoseNameIsOnlyAProviderIdSuffix()
    {
        // A name that is nothing but the suffix cleans to empty, exactly like a
        // nameless item: it cannot ground a collection name.
        var suffixOnly = Item(name: "{tvdb-466439}", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var named = Item(name: "Named", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-2));
        var match = Item(name: "Match", genres: ["Drama"]);

        var plans = Plan([suffixOnly, named, match]);

        var plan = Assert.Single(plans);
        Assert.Equal(named.Id, plan.SeedId);
    }

    [Fact]
    public void Plan_AllowsAnItemToAppearInMultipleSeedCollections()
    {
        // Each collection is planned independently: an item similar to several
        // Seeds belongs to each of their Recommendation Collections.
        var seedA = Item(name: "Seed A", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var seedB = Item(name: "Seed B", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-2));
        var shared = Item(name: "Shared", genres: ["Drama"]);

        var plans = Plan([seedA, seedB, shared]);

        Assert.Equal(2, plans.Count);
        Assert.All(plans, plan => Assert.Contains(shared.Id, plan.MemberIds));
    }

    [Fact]
    public void Plan_IsStableAcrossRepeatedRuns()
    {
        var seed = Item(name: "Seed", genres: ["Drama"], watched: true, lastPlayed: Now.AddHours(-1));
        var zebra = Item(name: "Zebra", genres: ["Drama"]);
        var apple = Item(name: "Apple", genres: ["Drama"]);
        var items = new List<ItemSnapshot> { seed, zebra, apple };

        var first = Plan(items);
        var second = Plan(items);

        // Compare content, not record identity: MemberIds are fresh lists each run.
        static IEnumerable<string> Shape(IReadOnlyList<RecommendationCollectionPlan> plans) =>
            plans.Select(plan => $"{plan.SeedId}|{plan.SeedTitle}|{plan.CollectionName}|{string.Join(",", plan.MemberIds)}");

        Assert.Equal(Shape(first), Shape(second));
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
