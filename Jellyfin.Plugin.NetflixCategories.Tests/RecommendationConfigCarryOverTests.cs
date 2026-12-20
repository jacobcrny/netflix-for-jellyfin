using System.Xml.Serialization;
using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// Configuration carry-over: a 1.2.1-era global configuration — carrying its now
/// removed <c>CollectionPrefix</c> element and lacking the Recommendation
/// Collections and orphan-cleanup fields — still deserializes: XmlSerializer
/// ignores the unknown prefix element, and the new global fields take safe
/// defaults (recommendations on, orphan cleanup on, 5 Seeds, 30-day lookback).
/// The real PluginConfiguration's base type lives in a Jellyfin assembly that is
/// absent from the test runtime, so a stand-in mirrors its global shape — the
/// same pattern as <see cref="CategoryDefinitionCarryOverTests"/> — and the new
/// fields' defaults come from the engine's own constants, which
/// PluginConfiguration also uses.
/// </summary>
public class RecommendationConfigCarryOverTests
{
    [Fact]
    public void LegacyGlobalXml_DeserializesWithDefaultsForTheNewFields()
    {
        const string legacyXml =
            "<ConfigurationFile>" +
            "<RemoveItemsThatNoLongerMatch>true</RemoveItemsThatNoLongerMatch>" +
            "<MaxItemsPerCategory>50</MaxItemsPerCategory>" +
            "<CollectionPrefix>Netflix - </CollectionPrefix>" +
            "</ConfigurationFile>";

        var serializer = new XmlSerializer(typeof(ConfigurationFile));
        using var reader = new StringReader(legacyXml);
        var configuration = (ConfigurationFile?)serializer.Deserialize(reader);

        Assert.NotNull(configuration);
        Assert.True(configuration.RemoveItemsThatNoLongerMatch);
        Assert.Equal(50, configuration.MaxItemsPerCategory);

        // The legacy <CollectionPrefix> element no longer maps to any property:
        // XmlSerializer ignores unknown elements, so the 1.2.1 document still
        // loads. New fields are absent from legacy configuration: defaults must
        // be safe.
        Assert.True(configuration.EnableRecommendationCollections);
        Assert.Equal(RecommendationSettings.DefaultSeedCount, configuration.RecommendationSeedCount);
        Assert.Equal(RecommendationSettings.DefaultLookbackDays, configuration.RecommendationLookbackDays);

        // Orphan cleanup defaults on: upgrading configurations delete Orphaned
        // Collections without any manual step (spec story: cleanup on by default).
        Assert.True(configuration.EnableOrphanCleanup);
    }

    [Fact]
    public void RecommendationDefaults_MatchTheSpec()
    {
        Assert.Equal(5, RecommendationSettings.DefaultSeedCount);
        Assert.Equal(30, RecommendationSettings.DefaultLookbackDays);
    }

    /// <summary>
    /// Stand-in for the serialized configuration document's global fields; mirrors
    /// PluginConfiguration's current global shape — the 1.2.1-era fields minus the
    /// removed CollectionPrefix, plus the Recommendation and orphan-cleanup fields
    /// with identical defaults. The numeric defaults come from the engine's shared
    /// defaults source — <see cref="ConfigurationDefaults"/> and
    /// <see cref="RecommendationSettings"/> — the same constants PluginConfiguration's
    /// initializers use, so the mirror restates no number of its own. Named
    /// ConfigurationFile so the XML root element matches, as in
    /// CategoryDefinitionCarryOverTests.
    /// </summary>
    public class ConfigurationFile
    {
        public bool RemoveItemsThatNoLongerMatch { get; set; } = true;

        public int MaxItemsPerCategory { get; set; } = ConfigurationDefaults.DefaultMaxItemsPerCategory;

        public bool EnableRecommendationCollections { get; set; } = true;

        public int RecommendationSeedCount { get; set; } = RecommendationSettings.DefaultSeedCount;

        public int RecommendationLookbackDays { get; set; } = RecommendationSettings.DefaultLookbackDays;

        public bool EnableOrphanCleanup { get; set; } = true;
    }
}
