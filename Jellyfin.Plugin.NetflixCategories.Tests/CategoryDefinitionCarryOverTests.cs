using System.Xml.Serialization;
using Jellyfin.Plugin.NetflixCategories.Configuration;
using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// Configuration carry-over: a 1.2.1-era category (without the new exclude and
/// year-window fields) still deserializes, taking safe defaults for the new
/// fields so existing categories keep their original behaviour. CategoryDefinition
/// is a plain type; no Jellyfin types are involved.
/// </summary>
public class CategoryDefinitionCarryOverTests
{
    [Fact]
    public void LegacyCategoryXml_DeserializesWithDefaultsForTheNewFields()
    {
        const string legacyXml =
            "<ConfigurationFile>" +
            "<Categories>" +
            "<CategoryDefinition>" +
            "<Name>Horror</Name>" +
            "<ItemType>Both</ItemType>" +
            "<Genres><string>Horror</string></Genres>" +
            "<Tags><string>Archive</string></Tags>" +
            "<SortBy>CommunityRating</SortBy>" +
            "</CategoryDefinition>" +
            "</Categories>" +
            "</ConfigurationFile>";

        var serializer = new XmlSerializer(typeof(ConfigurationFile));
        using var reader = new StringReader(legacyXml);
        var configuration = (ConfigurationFile?)serializer.Deserialize(reader);

        var category = Assert.Single(configuration?.Categories ?? []);
        Assert.Equal("Horror", category.Name);
        Assert.Equal("Both", category.ItemType);
        Assert.Equal(["Horror"], category.Genres);
        Assert.Equal(["Archive"], category.Tags);
        Assert.Equal("CommunityRating", category.SortBy);
        Assert.Null(category.MaxAgeDays);
        Assert.Null(category.MinCommunityRating);

        // New fields are absent from legacy configuration: defaults must be safe no-ops.
        Assert.Empty(category.ExcludeGenres);
        Assert.Empty(category.ExcludeTags);
        Assert.Null(category.YearMin);
        Assert.Null(category.YearMax);
    }

    [Fact]
    public void DefaultCategories_PreserveTheTwelveOriginalCategoriesWithoutTheNewFields()
    {
        var defaults = CategoryDefinition.GetDefaults();

        Assert.Equal(
            ["New Releases", "Trending Now", "Popular Movies", "Binge-Worthy Shows", "Action & Adventure", "Comedies", "Dramas", "Sci-Fi & Fantasy", "Horror", "Romance", "Documentaries", "Family & Kids"],
            defaults.Select(category => category.Name));
        Assert.All(defaults, category =>
        {
            Assert.Empty(category.ExcludeGenres);
            Assert.Empty(category.ExcludeTags);
            Assert.Null(category.YearMin);
            Assert.Null(category.YearMax);
        });
    }

    /// <summary>
    /// Stand-in for the serialized configuration document; only the categories
    /// array matters for carry-over behaviour.
    /// </summary>
    public class ConfigurationFile
    {
        public CategoryDefinition[] Categories { get; set; } = [];
    }

    // ---- Characterization: the twelve default Categories and their Matches ----

    /// <summary>
    /// Fixed reference time for the characterization run, so the age filter and
    /// the Random sort are deterministic.
    /// </summary>
    private static readonly DateTime RunTime = new(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// A fixed library corpus exercising every filter the default Categories use:
    /// both item kinds, the configured genres and the Kids tag, ratings above,
    /// below, and without a community rating, and premieres inside and outside
    /// the 730-day age window.
    /// </summary>
    private static readonly (string Name, CategoryItemKind Kind, string[] Genres, string[] Tags, float? Rating, DateTime Premiere)[] Corpus =
    [
        ("Fresh Blockbuster", CategoryItemKind.Movie, ["Action"], [], 8.0F, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc)),
        ("Old Classic", CategoryItemKind.Movie, ["Drama"], [], 9.0F, new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        ("Rated Drama Film", CategoryItemKind.Movie, ["Drama"], [], 7.5F, new DateTime(2025, 3, 15, 0, 0, 0, DateTimeKind.Utc)),
        ("Scary Series", CategoryItemKind.Series, ["Horror"], [], 7.8F, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)),
        ("Docuseries", CategoryItemKind.Series, ["Documentary"], [], 6.0F, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        ("Family Pic", CategoryItemKind.Movie, ["Family"], ["Kids"], 6.8F, new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc)),
        ("Kids Show", CategoryItemKind.Series, ["Children"], ["Kids"], 6.4F, new DateTime(2025, 5, 5, 0, 0, 0, DateTimeKind.Utc)),
        ("Unrated New", CategoryItemKind.Movie, ["Sci-Fi"], [], null, new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc)),
        ("Adventure Series", CategoryItemKind.Series, ["Adventure", "Romance"], [], 7.2F, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc)),
        ("Comedy Hit", CategoryItemKind.Movie, ["Comedy"], [], 6.9F, new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc)),
        ("Fantasy Flop", CategoryItemKind.Series, ["Fantasy"], [], 5.0F, new DateTime(2026, 3, 3, 0, 0, 0, DateTimeKind.Utc)),
        ("Old Romance", CategoryItemKind.Movie, ["Romance"], [], 8.2F, new DateTime(2018, 5, 5, 0, 0, 0, DateTimeKind.Utc)),
    ];

    private static List<ItemSnapshot> CorpusSnapshots() =>
        Corpus.Select(entry => new ItemSnapshot(
            Guid.NewGuid(),
            entry.Kind,
            entry.Name,
            entry.Genres,
            entry.Tags,
            entry.Premiere,
            entry.Premiere,
            entry.Rating,
            false)).ToList();

    /// <summary>
    /// The pinned Matches of each default Category, in selection order, as
    /// computed by the rule translation and engine as they behaved before the
    /// rule-shape move (issue #28's behaviour-preservation criterion).
    /// </summary>
    private static readonly Dictionary<string, string[]> ExpectedMatches = new()
    {
        ["New Releases"] = ["Unrated New", "Family Pic", "Fresh Blockbuster", "Fantasy Flop", "Scary Series", "Comedy Hit", "Kids Show", "Rated Drama Film"],
        ["Trending Now"] = ["Old Classic", "Old Romance", "Fresh Blockbuster", "Scary Series", "Rated Drama Film", "Adventure Series"],
        ["Popular Movies"] = ["Old Classic", "Old Romance", "Fresh Blockbuster", "Rated Drama Film", "Comedy Hit", "Family Pic"],
        ["Binge-Worthy Shows"] = ["Scary Series", "Adventure Series"],
        ["Action & Adventure"] = ["Fresh Blockbuster", "Adventure Series"],
        ["Comedies"] = ["Comedy Hit"],
        ["Dramas"] = ["Old Classic", "Rated Drama Film"],
        ["Sci-Fi & Fantasy"] = ["Fantasy Flop", "Unrated New"],
        ["Horror"] = ["Scary Series"],
        ["Romance"] = ["Old Romance", "Adventure Series"],
        ["Documentaries"] = ["Docuseries"],
        ["Family & Kids"] = ["Family Pic", "Kids Show"],
    };

    /// <summary>
    /// Characterization of the behaviour-preservation criterion (issue #28): each
    /// of the twelve default Categories, translated by the real
    /// <see cref="CategoryRuleTranslation"/>, selects exactly the Matches it
    /// selected before the rule-shape move. The expected lists were pinned from
    /// the pre-move behaviour and verified against it before the translation was
    /// extracted — they are not derived from the code under test.
    /// </summary>
    [Fact]
    public void DefaultCategories_SelectThePinnedMatchesThroughTheRealRuleTranslation()
    {
        var defaults = CategoryDefinition.GetDefaults();
        Assert.Equal(ExpectedMatches.Count, defaults.Length);

        foreach (var definition in defaults)
        {
            Assert.True(ExpectedMatches.ContainsKey(definition.Name), $"No pinned Matches for default Category '{definition.Name}'.");

            var selected = CategoryEngine
                .SelectMatches(CorpusSnapshots(), CategoryRuleTranslation.Translate(definition), 500, RunTime)
                .Select(item => item.Name)
                .ToList();

            Assert.Equal(ExpectedMatches[definition.Name], selected);
        }
    }

    /// <summary>
    /// Configurations carry hand-edited strings: an unknown item-type filter or
    /// sort mode translates to the safe default (both kinds, newest-first
    /// premiere order) rather than dropping every item or failing the run.
    /// </summary>
    [Fact]
    public void UnknownRuleStrings_TranslateToSafeDefaults()
    {
        var definition = new CategoryDefinition
        {
            ItemType = "Whatever",
            SortBy = "Surprise",
        };

        var rule = CategoryRuleTranslation.Translate(definition);

        Assert.Equal(CategoryItemTypeFilter.Both, rule.ItemType);
        Assert.Equal(CategorySortOrder.PremiereDate, rule.SortBy);
    }

    /// <summary>
    /// The translation carries every persisted field of a CategoryDefinition onto
    /// the engine's CategoryRule — including the newer exclude, year-window, and
    /// UnwatchedOnly fields — so a definition round-trips through the seam whole.
    /// </summary>
    [Fact]
    public void Translation_CarriesEveryPersistedFieldOntoTheRule()
    {
        var definition = new CategoryDefinition
        {
            Name = "Complete",
            ItemType = "Movie",
            Genres = ["Action", "Adventure"],
            Tags = ["Kids"],
            MaxAgeDays = 30,
            MinCommunityRating = 7.0F,
            SortBy = "CommunityRating",
            ExcludeGenres = ["Thriller"],
            ExcludeTags = ["Archive"],
            YearMin = 1990,
            YearMax = 1999,
            UnwatchedOnly = true,
        };

        var rule = CategoryRuleTranslation.Translate(definition);

        Assert.Equal(CategoryItemTypeFilter.Movie, rule.ItemType);
        Assert.Equal(["Action", "Adventure"], rule.Genres);
        Assert.Equal(["Kids"], rule.Tags);
        Assert.Equal(30, rule.MaxAgeDays);
        Assert.Equal(7.0F, rule.MinCommunityRating);
        Assert.Equal(CategorySortOrder.CommunityRating, rule.SortBy);
        Assert.Equal(["Thriller"], rule.ExcludeGenres);
        Assert.Equal(["Archive"], rule.ExcludeTags);
        Assert.Equal(1990, rule.YearMin);
        Assert.Equal(1999, rule.YearMax);
        Assert.True(rule.UnwatchedOnly);
    }
}