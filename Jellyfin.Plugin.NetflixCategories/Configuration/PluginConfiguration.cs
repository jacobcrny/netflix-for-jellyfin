using Jellyfin.Plugin.NetflixCategories.Engine;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.NetflixCategories.Configuration;

/// <summary>
/// Netflix Categories plugin configuration.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether existing managed collections are synchronized by removing items that no longer match.
    /// </summary>
    public bool RemoveItemsThatNoLongerMatch { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum number of items in each generated collection. Defaults to
    /// <see cref="ConfigurationDefaults.DefaultMaxItemsPerCategory"/>.
    /// </summary>
    public int MaxItemsPerCategory { get; set; } = ConfigurationDefaults.DefaultMaxItemsPerCategory;

    /// <summary>
    /// Gets or sets the configured categories.
    /// </summary>
    public CategoryDefinition[] Categories { get; set; } = CategoryDefinition.GetDefaults();

    /// <summary>
    /// Gets or sets a value indicating whether per-user "Because You Watched" Recommendation Collections —
    /// household-visible BoxSets — are built. Defaults to
    /// <see langword="true"/>; configurations predating this field keep the feature on.
    /// </summary>
    public bool EnableRecommendationCollections { get; set; } = true;

    /// <summary>
    /// Gets or sets the cap on distinct genres each user's Recommendation Collections span: one
    /// Recommendation Collection per genre,
    /// represented by that genre's best-ranked Seed (ADR 0003). Defaults to
    /// <see cref="RecommendationSettings.DefaultSeedCount"/>; configurations predating this field keep the default.
    /// </summary>
    public int RecommendationSeedCount { get; set; } = RecommendationSettings.DefaultSeedCount;

    /// <summary>
    /// Gets or sets the size of the Seed lookback window, in days: only items a user has User-Watched within the window can seed
    /// that user's Recommendation Collections. Defaults to <see cref="RecommendationSettings.DefaultLookbackDays"/>; configurations
    /// predating this field keep the default.
    /// </summary>
    public int RecommendationLookbackDays { get; set; } = RecommendationSettings.DefaultLookbackDays;

    /// <summary>
    /// Gets or sets a value indicating whether Orphaned Collections — Managed Collections whose Category was removed
    /// from configuration — are deleted during runs. Defaults to
    /// <see langword="true"/>; configurations predating this field keep cleanup on. When off, Orphaned Collections
    /// are still planned and logged, but nothing is deleted.
    /// </summary>
    public bool EnableOrphanCleanup { get; set; } = true;

    /// <summary>
    /// Gets or sets the optional TMDB API key used to fetch posters for Recommendation Collections whose Seed
    /// poster cannot be resolved locally. Defaults to the empty string (source skipped); configurations predating
    /// this field keep the source skipped. The key is never logged or committed.
    /// </summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets the shared upper bound the Max Items Per Category input reflects: the settings page
    /// reads this instead of restating the number. Computed from the shared member cap — served
    /// read-only with the configuration for the page; never user-editable, never persisted.
    /// </summary>
    public int MaxItemsPerCategoryCap => MemberCap.Max;

    /// <summary>
    /// Gets the shared upper bound the Recommendation seeds input reflects. Served read-only with
    /// the configuration for the settings page; never user-editable, never persisted.
    /// </summary>
    public int RecommendationSeedCountCap => ConfigurationDefaults.MaxSeedCount;

    /// <summary>
    /// Gets the shared upper bound the Recommendation lookback-days input reflects. Served
    /// read-only with the configuration for the settings page; never user-editable, never
    /// persisted. The engine enforces only the lower bound (at least one day).
    /// </summary>
    public int RecommendationLookbackDaysCap => ConfigurationDefaults.MaxLookbackDays;
}

/// <summary>
/// A category definition used to build a Jellyfin collection.
/// </summary>
public class CategoryDefinition
{
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets item type: Movie, Series, or Both.
    /// </summary>
    public string ItemType { get; set; } = "Both";

    public string[] Genres { get; set; } = [];

    public string[] Tags { get; set; } = [];

    public int? MaxAgeDays { get; set; }

    public float? MinCommunityRating { get; set; }

    public string SortBy { get; set; } = "PremiereDate";

    /// <summary>
    /// Gets or sets a value indicating whether the Category takes part in runs.
    /// A Disabled Category is frozen: its Managed Collection is neither synced
    /// nor cleaned up until the Category is re-enabled or removed. Defaults to
    /// <see langword="true"/>, so configurations predating this field keep their
    /// current behavior.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets genres excluded from the category; items carrying any of them never match. Older configurations leave this empty.
    /// </summary>
    public string[] ExcludeGenres { get; set; } = [];

    /// <summary>
    /// Gets or sets tags excluded from the category; items carrying any of them never match. Older configurations leave this empty.
    /// </summary>
    public string[] ExcludeTags { get; set; } = [];

    /// <summary>
    /// Gets or sets the earliest release year, inclusive; when set, items without a premiere date are excluded. Older configurations leave this unset.
    /// </summary>
    public int? YearMin { get; set; }

    /// <summary>
    /// Gets or sets the latest release year, inclusive; when set, items without a premiere date are excluded. Older configurations leave this unset.
    /// </summary>
    public int? YearMax { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the category only includes items that no user has Watched yet. Defaults to false, so existing configuration keeps its current behavior.
    /// </summary>
    public bool UnwatchedOnly { get; set; }

    public static CategoryDefinition[] GetDefaults()
    {
        return
        [
            new() { Name = "New Releases", ItemType = "Both", MaxAgeDays = 730, SortBy = "PremiereDate" },
            new() { Name = "Trending Now", ItemType = "Both", MinCommunityRating = 7.0F, SortBy = "CommunityRating" },
            new() { Name = "Popular Movies", ItemType = "Movie", MinCommunityRating = 6.5F, SortBy = "CommunityRating" },
            new() { Name = "Binge-Worthy Shows", ItemType = "Series", MinCommunityRating = 7.0F, SortBy = "CommunityRating" },
            new() { Name = "Action & Adventure", ItemType = "Both", Genres = ["Action", "Adventure"], SortBy = "CommunityRating" },
            new() { Name = "Comedies", ItemType = "Both", Genres = ["Comedy"], SortBy = "CommunityRating" },
            new() { Name = "Dramas", ItemType = "Both", Genres = ["Drama"], SortBy = "CommunityRating" },
            new() { Name = "Sci-Fi & Fantasy", ItemType = "Both", Genres = ["Science Fiction", "Sci-Fi", "Fantasy"], SortBy = "CommunityRating" },
            new() { Name = "Horror", ItemType = "Both", Genres = ["Horror"], SortBy = "CommunityRating" },
            new() { Name = "Romance", ItemType = "Both", Genres = ["Romance"], SortBy = "CommunityRating" },
            new() { Name = "Documentaries", ItemType = "Both", Genres = ["Documentary"], SortBy = "CommunityRating" },
            new() { Name = "Family & Kids", ItemType = "Both", Genres = ["Family", "Children"], Tags = ["Kids"], SortBy = "CommunityRating" }
        ];
    }
}
