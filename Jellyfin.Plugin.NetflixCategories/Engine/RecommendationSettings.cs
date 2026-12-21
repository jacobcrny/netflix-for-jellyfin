namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// A plain snapshot of the Recommendation Collections settings, as consumed by
/// the <see cref="RecommendationPlanner"/>. Contains no Jellyfin types.
/// </summary>
/// <param name="Enabled">Global toggle for Recommendation Collections; when false, the planner produces an empty plan.</param>
/// <param name="SeedCount">How many of the Watched items within the lookback window with the most Qualifying Results become Seeds; recency is only a tie-breaker.</param>
/// <param name="LookbackDays">Size of the lookback window, in days: only items last played within the window can become Seeds.</param>
public sealed record RecommendationSettings(
    bool Enabled,
    int SeedCount,
    int LookbackDays)
{
    /// <summary>
    /// The default number of Seeds: the five Watched items with the most Qualifying Results.
    /// </summary>
    public const int DefaultSeedCount = 5;

    /// <summary>
    /// The default lookback window: the last 30 days.
    /// </summary>
    public const int DefaultLookbackDays = 30;
}
