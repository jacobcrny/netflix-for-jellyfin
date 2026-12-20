using Jellyfin.Plugin.NetflixCategories.Configuration;
using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the pure Category Engine: snapshots + config in,
/// ordered selections out. Rules are built through the real
/// <see cref="CategoryRuleTranslation"/> — the same translation the adapter uses —
/// so these tests exercise the real definition-to-rule pipeline, not a mirrored
/// shape. No Jellyfin types or mocks are involved.
/// </summary>
public class CategoryEngineTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);

    private static ItemSnapshot Item(
        CategoryItemKind kind = CategoryItemKind.Movie,
        string name = "",
        string[]? genres = null,
        string[]? tags = null,
        DateTime? premiereDate = null,
        DateTime? dateCreated = null,
        float? rating = null,
        Guid? id = null,
        bool watched = false) => new(
            id ?? Guid.NewGuid(),
            kind,
            name,
            genres ?? [],
            tags ?? [],
            premiereDate,
            dateCreated ?? new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            rating,
            watched);

    private static CategoryRule Rule(
        string itemType = "Both",
        string[]? genres = null,
        string[]? tags = null,
        int? maxAgeDays = null,
        float? minRating = null,
        string sortBy = "PremiereDate",
        string[]? excludeGenres = null,
        string[]? excludeTags = null,
        int? yearMin = null,
        int? yearMax = null,
        bool unwatchedOnly = false) => CategoryRuleTranslation.Translate(new CategoryDefinition
        {
            ItemType = itemType,
            Genres = genres ?? [],
            Tags = tags ?? [],
            MaxAgeDays = maxAgeDays,
            MinCommunityRating = minRating,
            SortBy = sortBy,
            ExcludeGenres = excludeGenres ?? [],
            ExcludeTags = excludeTags ?? [],
            YearMin = yearMin,
            YearMax = yearMax,
            UnwatchedOnly = unwatchedOnly,
        });

    private static IReadOnlyList<Guid> SelectIds(IEnumerable<ItemSnapshot> items, CategoryRule rule, int maxItems = 500) =>
        CategoryEngine.SelectMatches(items, rule, maxItems, Now).Select(i => i.Id).ToList();

    [Fact]
    public void SelectMatches_KeepsItemWithAnyConfiguredGenre()
    {
        var action = Item(genres: ["Action", "Drama"]);
        var documentary = Item(genres: ["Documentary"]);

        var selected = SelectIds([action, documentary], Rule(genres: ["Action", "Adventure"]));

        Assert.Equal([action.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsItemWhenNoGenresAreConfigured()
    {
        var any = Item(genres: ["Documentary"]);

        var selected = SelectIds([any], Rule(genres: []));

        Assert.Equal([any.Id], selected);
    }

    [Fact]
    public void SelectMatches_MatchesGenresCaseInsensitively()
    {
        var item = Item(genres: ["science fiction"]);

        var selected = SelectIds([item], Rule(genres: ["Science Fiction"]));

        Assert.Equal([item.Id], selected);
    }

    [Fact]
    public void SelectMatches_DropsItemWithoutGenresWhenGenresAreConfigured()
    {
        var item = Item(genres: []);

        var selected = SelectIds([item], Rule(genres: ["Horror"]));

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectMatches_KeepsOnlyMoviesForMovieItemType()
    {
        var movie = Item(kind: CategoryItemKind.Movie);
        var series = Item(kind: CategoryItemKind.Series);

        var selected = SelectIds([movie, series], Rule(itemType: "Movie"));

        Assert.Equal([movie.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsOnlySeriesForSeriesItemTypeAliases()
    {
        var movie = Item(kind: CategoryItemKind.Movie);
        var series = Item(kind: CategoryItemKind.Series);

        foreach (var itemType in new[] { "Series", "Show", "Shows", "series", "SHOWS" })
        {
            var selected = SelectIds([movie, series], Rule(itemType: itemType));

            Assert.Equal([series.Id], selected);
        }
    }

    [Fact]
    public void SelectMatches_KeepsBothKindsForBothOrUnknownItemType()
    {
        var movie = Item(kind: CategoryItemKind.Movie);
        var series = Item(kind: CategoryItemKind.Series);

        foreach (var itemType in new[] { "Both", "both", "", "Whatever" })
        {
            var selected = SelectIds([movie, series], Rule(itemType: itemType));

            Assert.Equal([movie.Id, series.Id], selected);
        }
    }

    [Fact]
    public void SelectMatches_IgnoresSurroundingWhitespaceInItemType()
    {
        var movie = Item(kind: CategoryItemKind.Movie);
        var series = Item(kind: CategoryItemKind.Series);

        var selected = SelectIds([movie, series], Rule(itemType: "  MoViE  "));

        Assert.Equal([movie.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsItemWithAnyConfiguredTag()
    {
        var kids = Item(tags: ["Kids", "FamilyNight"]);
        var other = Item(tags: ["Archive"]);

        var selected = SelectIds([kids, other], Rule(tags: ["Kids"]));

        Assert.Equal([kids.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsItemWhenNoTagsAreConfigured()
    {
        var any = Item(tags: ["Archive"]);

        var selected = SelectIds([any], Rule(tags: []));

        Assert.Equal([any.Id], selected);
    }

    [Fact]
    public void SelectMatches_MatchesTagsCaseInsensitively()
    {
        var item = Item(tags: ["kids"]);

        var selected = SelectIds([item], Rule(tags: ["Kids"]));

        Assert.Equal([item.Id], selected);
    }

    [Fact]
    public void SelectMatches_DropsItemWithoutTagsWhenTagsAreConfigured()
    {
        var item = Item(tags: []);

        var selected = SelectIds([item], Rule(tags: ["Kids"]));

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectMatches_KeepsOldItemsWhenNoMaxAgeIsConfigured()
    {
        var old = Item(premiereDate: new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var selected = SelectIds([old], Rule(maxAgeDays: null));

        Assert.Equal([old.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsItemsWithinTheAgeWindow()
    {
        var recent = Item(premiereDate: Now.AddDays(-10));

        var selected = SelectIds([recent], Rule(maxAgeDays: 30));

        Assert.Equal([recent.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsItemExactlyAtTheAgeBoundary()
    {
        var item = Item(premiereDate: Now.AddDays(-30));

        var selected = SelectIds([item], Rule(maxAgeDays: 30));

        Assert.Equal([item.Id], selected);
    }

    [Fact]
    public void SelectMatches_DropsItemOlderThanTheAgeWindow()
    {
        var item = Item(premiereDate: Now.AddDays(-30).AddMinutes(-1));

        var selected = SelectIds([item], Rule(maxAgeDays: 30));

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectMatches_UsesDateCreatedWhenPremiereDateIsMissing()
    {
        var recent = Item(premiereDate: null, dateCreated: Now.AddDays(-10));
        var old = Item(premiereDate: null, dateCreated: Now.AddDays(-100));

        var selected = SelectIds([recent, old], Rule(maxAgeDays: 30));

        Assert.Equal([recent.Id], selected);
    }

    [Fact]
    public void SelectMatches_PrefersPremiereDateOverDateCreated()
    {
        var item = Item(premiereDate: Now.AddDays(-10), dateCreated: new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var selected = SelectIds([item], Rule(maxAgeDays: 30));

        Assert.Equal([item.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsAllItemsWhenNoMinimumRatingIsConfigured()
    {
        var unrated = Item(rating: null);

        var selected = SelectIds([unrated], Rule(minRating: null));

        Assert.Equal([unrated.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsItemsAtOrAboveTheMinimumRating()
    {
        var item = Item(rating: 7.0F);

        var selected = SelectIds([item], Rule(minRating: 7.0F));

        Assert.Equal([item.Id], selected);
    }

    [Fact]
    public void SelectMatches_DropsItemsBelowTheMinimumRating()
    {
        var item = Item(rating: 6.9F);

        var selected = SelectIds([item], Rule(minRating: 7.0F));

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectMatches_DropsUnratedItemsWhenMinimumRatingIsConfigured()
    {
        var item = Item(rating: null);

        var selected = SelectIds([item], Rule(minRating: 7.0F));

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectMatches_SortsByPremiereDateDescendingByDefault()
    {
        var oldest = Item(premiereDate: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newest = Item(premiereDate: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var middle = Item(premiereDate: new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var selected = SelectIds([oldest, newest, middle], Rule(sortBy: "PremiereDate"));

        Assert.Equal([newest.Id, middle.Id, oldest.Id], selected);
    }

    [Fact]
    public void SelectMatches_BreaksPremiereDateTiesWithCommunityRatingDescending()
    {
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var highlyRated = Item(premiereDate: date, rating: 8.5F);
        var lightlyRated = Item(premiereDate: date, rating: 6.0F);

        var selected = SelectIds([lightlyRated, highlyRated], Rule(sortBy: "PremiereDate"));

        Assert.Equal([highlyRated.Id, lightlyRated.Id], selected);
    }

    [Fact]
    public void SelectMatches_SortsByCommunityRatingWhenConfigured()
    {
        var lowest = Item(premiereDate: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), rating: 6.0F);
        var highest = Item(premiereDate: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), rating: 9.0F);
        var middle = Item(premiereDate: new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc), rating: 7.5F);

        var selected = SelectIds([lowest, highest, middle], Rule(sortBy: "CommunityRating"));

        Assert.Equal([highest.Id, middle.Id, lowest.Id], selected);
    }

    [Fact]
    public void SelectMatches_BreaksCommunityRatingTiesWithPremiereDateDescending()
    {
        var older = Item(premiereDate: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), rating: 8.0F);
        var newer = Item(premiereDate: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), rating: 8.0F);

        var selected = SelectIds([older, newer], Rule(sortBy: "CommunityRating"));

        Assert.Equal([newer.Id, older.Id], selected);
    }

    [Fact]
    public void SelectMatches_MatchesSortModeCaseInsensitively()
    {
        var lowest = Item(premiereDate: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), rating: 6.0F);
        var highest = Item(premiereDate: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), rating: 9.0F);

        var selected = SelectIds([lowest, highest], Rule(sortBy: "communityRATING"));

        Assert.Equal([highest.Id, lowest.Id], selected);
    }

    [Fact]
    public void SelectMatches_TreatsMissingRatingAsZeroWhenSortingByRating()
    {
        var rated = Item(premiereDate: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), rating: 5.0F);
        var unrated = Item(premiereDate: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), rating: null);

        var selected = SelectIds([unrated, rated], Rule(sortBy: "CommunityRating"));

        Assert.Equal([rated.Id, unrated.Id], selected);
    }

    [Fact]
    public void SelectMatches_UsesDateCreatedForSortingWhenPremiereDateIsMissing()
    {
        var withPremiere = Item(premiereDate: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var createdOnly = Item(premiereDate: null, dateCreated: new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var selected = SelectIds([createdOnly, withPremiere], Rule(sortBy: "PremiereDate"));

        Assert.Equal([withPremiere.Id, createdOnly.Id], selected);
    }

    [Fact]
    public void SelectMatches_PreservesInputOrderForExactTies()
    {
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var first = Item(premiereDate: date, rating: 7.0F);
        var second = Item(premiereDate: date, rating: 7.0F);

        var selected = SelectIds([first, second], Rule(sortBy: "PremiereDate"));

        Assert.Equal([first.Id, second.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsOnlyTheTopMaxItemsAfterSorting()
    {
        var oldest = Item(premiereDate: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newest = Item(premiereDate: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var middle = Item(premiereDate: new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var extra = Item(premiereDate: new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var extra2 = Item(premiereDate: new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var selected = SelectIds([oldest, newest, middle, extra, extra2], Rule(sortBy: "PremiereDate"), maxItems: 3);

        Assert.Equal([newest.Id, extra2.Id, middle.Id], selected);
    }

    [Fact]
    public void SelectMatches_TreatsMaxItemsBelowOneAsOne()
    {
        var newest = Item(premiereDate: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var older = Item(premiereDate: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var selected = SelectIds([older, newest], Rule(sortBy: "PremiereDate"), maxItems: 0);

        Assert.Equal([newest.Id], selected);
    }

    [Fact]
    public void SelectMatches_CapsMaxItemsAtFiveHundred()
    {
        var items = Enumerable.Range(0, 501)
            .Select(i => Item(premiereDate: Now.AddDays(-i)))
            .ToList();

        var selected = SelectIds(items, Rule(sortBy: "PremiereDate"), maxItems: 1000);

        Assert.Equal(500, selected.Count);
        Assert.Equal(items[0].Id, selected[0]);
    }

    [Theory]
    [InlineData("movies")]
    [InlineData("MOVIES")]
    public void SelectMatches_KeepsOnlyMoviesForPluralMovieItemType(string itemType)
    {
        var movie = Item(kind: CategoryItemKind.Movie);
        var series = Item(kind: CategoryItemKind.Series);

        var selected = SelectIds([movie, series], Rule(itemType: itemType));

        Assert.Equal([movie.Id], selected);
    }

    [Fact]
    public void SelectMatches_AppliesEveryRuleTogether()
    {
        var match = Item(kind: CategoryItemKind.Movie, genres: ["Action"], rating: 8.0F, premiereDate: Now.AddDays(-5));
        var tooLowRated = Item(kind: CategoryItemKind.Movie, genres: ["Action"], rating: 6.5F, premiereDate: Now.AddDays(-5));
        var wrongKind = Item(kind: CategoryItemKind.Series, genres: ["Action"], rating: 9.0F, premiereDate: Now.AddDays(-5));
        var wrongGenre = Item(kind: CategoryItemKind.Movie, genres: ["Comedy"], rating: 9.0F, premiereDate: Now.AddDays(-5));
        var tooOld = Item(kind: CategoryItemKind.Movie, genres: ["Action"], rating: 9.0F, premiereDate: Now.AddDays(-100));

        var rule = Rule(itemType: "Movie", genres: ["Action"], maxAgeDays: 30, minRating: 7.0F, sortBy: "CommunityRating");
        var selected = SelectIds([tooLowRated, wrongKind, wrongGenre, tooOld, match], rule);

        Assert.Equal([match.Id], selected);
    }

    [Fact]
    public void SelectMatches_DropsItemWithExcludedGenre()
    {
        var thriller = Item(genres: ["Thriller"]);
        var documentary = Item(genres: ["Documentary"]);

        var selected = SelectIds([thriller, documentary], Rule(genres: ["Thriller"], excludeGenres: ["Documentary"]));

        Assert.Equal([thriller.Id], selected);
    }

    [Fact]
    public void SelectMatches_DropsItemCarryingAnyExcludedGenreEvenWithOtherGenres()
    {
        var item = Item(genres: ["Thriller", "Documentary"]);

        var selected = SelectIds([item], Rule(genres: ["Thriller"], excludeGenres: ["Documentary"]));

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectMatches_MatchesExcludedGenresCaseInsensitively()
    {
        var item = Item(genres: ["HORROR"]);

        var selected = SelectIds([item], Rule(excludeGenres: ["horror"]));

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectMatches_DropsItemWithExcludedTag()
    {
        var keep = Item(tags: ["Kids", "Featured"]);
        var drop = Item(tags: ["Kids", "Archive"]);

        var selected = SelectIds([keep, drop], Rule(tags: ["Kids"], excludeTags: ["Archive"]));

        Assert.Equal([keep.Id], selected);
    }

    [Fact]
    public void SelectMatches_MatchesExcludedTagsCaseInsensitively()
    {
        var item = Item(tags: ["ARCHIVE"]);

        var selected = SelectIds([item], Rule(excludeTags: ["archive"]));

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectMatches_KeepsItemsWhenNoExcludesAreConfigured()
    {
        var item = Item(genres: ["Horror"], tags: ["Kids"]);

        var selected = SelectIds([item], Rule(excludeGenres: [], excludeTags: []));

        Assert.Equal([item.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsOnlyItemsInsideTheYearWindow()
    {
        var tooOld = Item(premiereDate: new DateTime(1989, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        var inside = Item(premiereDate: new DateTime(1995, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var tooNew = Item(premiereDate: new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var selected = SelectIds([tooOld, inside, tooNew], Rule(yearMin: 1990, yearMax: 1999));

        Assert.Equal([inside.Id], selected);
    }

    [Fact]
    public void SelectMatches_TreatsYearWindowBoundariesAsInclusive()
    {
        var atMin = Item(premiereDate: new DateTime(1990, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var atMax = Item(premiereDate: new DateTime(1999, 12, 31, 0, 0, 0, DateTimeKind.Utc));

        var selected = SelectIds([atMin, atMax], Rule(yearMin: 1990, yearMax: 1999));

        Assert.Equal([atMax.Id, atMin.Id], selected);
    }

    [Fact]
    public void SelectMatches_AppliesOnlyTheConfiguredSideOfTheYearWindow()
    {
        var older = Item(premiereDate: new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var recent = Item(premiereDate: new DateTime(2015, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var withMinOnly = SelectIds([older, recent], Rule(yearMin: 1990));
        var withMaxOnly = SelectIds([older, recent], Rule(yearMax: 1999));

        Assert.Equal([recent.Id], withMinOnly);
        Assert.Equal([older.Id], withMaxOnly);
    }

    [Fact]
    public void SelectMatches_DropsItemWithoutPremiereDateWhenYearWindowIsSet()
    {
        var noYear = Item(premiereDate: null, dateCreated: new DateTime(1995, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var selected = SelectIds([noYear], Rule(yearMin: 1990, yearMax: 1999));

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectMatches_KeepsItemWithoutPremiereDateWhenNoYearWindowIsConfigured()
    {
        var noYear = Item(premiereDate: null);

        var selected = SelectIds([noYear], Rule(yearMin: null, yearMax: null));

        Assert.Equal([noYear.Id], selected);
    }

    [Fact]
    public void SelectMatches_SortsAlphabeticallyByCaseInsensitiveName()
    {
        var zebra = Item(name: "zebra");
        var apple = Item(name: "Apple");
        var mango = Item(name: "mango");
        var banana = Item(name: "Banana");

        var selected = SelectIds([zebra, apple, mango, banana], Rule(sortBy: "Alphabetical"));

        Assert.Equal([apple.Id, banana.Id, mango.Id, zebra.Id], selected);
    }

    [Fact]
    public void SelectMatches_MatchesAlphabeticalSortModeCaseInsensitively()
    {
        var zebra = Item(name: "zebra");
        var apple = Item(name: "Apple");

        var selected = SelectIds([zebra, apple], Rule(sortBy: "alphabetical"));

        Assert.Equal([apple.Id, zebra.Id], selected);
    }

    [Fact]
    public void SelectMatches_RandomSortReshufflesAcrossRuns()
    {
        var items = Enumerable.Range(0, 24)
            .Select(i => Item(name: $"Item {i:D2}", premiereDate: Now.AddDays(-i)))
            .ToList();
        var rule = Rule(sortBy: "Random");

        // Each run happens at a distinct time; orderings must vary between runs.
        var orderings = Enumerable.Range(0, 10)
            .Select(run => string.Join(",", CategoryEngine.SelectMatches(items, rule, 500, Now.AddSeconds(run)).Select(i => i.Id)))
            .ToList();

        Assert.True(orderings.Distinct().Count() > 1, "Random sort produced the same ordering across runs.");
    }

    [Fact]
    public void SelectMatches_RandomSortKeepsEveryItemAndRespectsMaxItems()
    {
        var items = Enumerable.Range(0, 10)
            .Select(i => Item(name: $"Item {i:D2}"))
            .ToList();
        var rule = Rule(sortBy: "Random");

        var selected = CategoryEngine.SelectMatches(items, rule, 4, Now);

        Assert.Equal(4, selected.Count);
        Assert.All(selected, item => Assert.Contains(items, candidate => candidate.Id == item.Id));
    }

    [Fact]
    public void SelectMatches_RandomSortIsRepeatableWithinASingleRun()
    {
        var items = Enumerable.Range(0, 10)
            .Select(i => Item(name: $"Item {i:D2}"))
            .ToList();
        var rule = Rule(sortBy: "Random");

        var first = CategoryEngine.SelectMatches(items, rule, 500, Now).Select(i => i.Id).ToList();
        var second = CategoryEngine.SelectMatches(items, rule, 500, Now).Select(i => i.Id).ToList();

        Assert.Equal(first, second);
    }

    [Fact]
    public void SelectMatches_AppliesExcludesAndYearWindowTogether()
    {
        var match = Item(genres: ["Thriller"], premiereDate: new DateTime(1995, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var excludedGenre = Item(genres: ["Thriller", "Documentary"], premiereDate: new DateTime(1994, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var excludedTag = Item(genres: ["Thriller"], tags: ["Archive"], premiereDate: new DateTime(1993, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var tooOld = Item(genres: ["Thriller"], premiereDate: new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var tooNew = Item(genres: ["Thriller"], premiereDate: new DateTime(2005, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var noYear = Item(genres: ["Thriller"], premiereDate: null);

        var rule = Rule(genres: ["Thriller"], excludeGenres: ["Documentary"], excludeTags: ["Archive"], yearMin: 1990, yearMax: 1999);
        var selected = SelectIds([excludedGenre, excludedTag, tooOld, tooNew, noYear, match], rule);

        Assert.Equal([match.Id], selected);
    }

    [Fact]
    public void SelectMatches_ExcludesItemsWatchedByAnyUserWhenUnwatchedOnlyIsSet()
    {
        // The Watched flag is the adapter's any-user aggregation: one play by anyone
        // in the household sets it, and UnwatchedOnly then excludes the item for all.
        var unwatched = Item(premiereDate: Now.AddDays(-2));
        var watched = Item(premiereDate: Now.AddDays(-1), watched: true);

        var selected = SelectIds([watched, unwatched], Rule(unwatchedOnly: true));

        Assert.Equal([unwatched.Id], selected);
    }

    [Fact]
    public void SelectMatches_KeepsWatchedItemsWhenUnwatchedOnlyIsNotSet()
    {
        var watched = Item(premiereDate: Now.AddDays(-1), watched: true);

        var selected = SelectIds([watched], Rule());

        Assert.Equal([watched.Id], selected);
    }

    [Fact]
    public void SelectMatches_AppliesUnwatchedOnlyTogetherWithTheOtherRules()
    {
        var match = Item(kind: CategoryItemKind.Movie, genres: ["Action"], rating: 8.0F, premiereDate: Now.AddDays(-5));
        var watchedMatch = Item(kind: CategoryItemKind.Movie, genres: ["Action"], rating: 9.0F, premiereDate: Now.AddDays(-1), watched: true);
        var wrongGenre = Item(kind: CategoryItemKind.Movie, genres: ["Comedy"], rating: 9.0F, premiereDate: Now.AddDays(-1));

        var rule = Rule(itemType: "Movie", genres: ["Action"], minRating: 7.0F, sortBy: "CommunityRating", unwatchedOnly: true);
        var selected = SelectIds([watchedMatch, wrongGenre, match], rule);

        Assert.Equal([match.Id], selected);
    }

    [Fact]
    public void SelectMatches_FiltersWatchedItemsBeforeCappingToMaxItems()
    {
        var watched = Enumerable.Range(0, 3)
            .Select(i => Item(premiereDate: Now.AddDays(-i), watched: true))
            .ToList();
        var unwatched = Enumerable.Range(0, 3)
            .Select(i => Item(premiereDate: Now.AddDays(-10 - i)))
            .ToList();

        var selected = SelectIds(watched.Concat(unwatched), Rule(unwatchedOnly: true), maxItems: 2);

        Assert.Equal([unwatched[0].Id, unwatched[1].Id], selected);
    }
}
