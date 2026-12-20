using System.Xml.Serialization;
using Jellyfin.Plugin.NetflixCategories.Configuration;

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
}