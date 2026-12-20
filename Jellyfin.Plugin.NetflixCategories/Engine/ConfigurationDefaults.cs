namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The one source of truth for the plugin's numeric configuration defaults and
/// caps: the plugin configuration's initializers state them once, the settings
/// page reflects them through the plugin configuration API instead of restating
/// them, the engine clamps through the same caps, and the carry-over tests read
/// the same constants. Pure — contains no Jellyfin types, following the
/// <see cref="RecommendationSettings"/> pattern.
/// </summary>
public static class ConfigurationDefaults
{
    /// <summary>
    /// The default Max Items Per Category: the member count a Managed Collection
    /// starts with, a requested cap that must sit inside the shared
    /// <see cref="MemberCap.Max"/> cap.
    /// </summary>
    public const int DefaultMaxItemsPerCategory = 50;

    /// <summary>
    /// The most Seeds a single run plans for. Distinct from the shared member cap
    /// (<see cref="MemberCap"/>), which caps the members of each collection.
    /// </summary>
    public const int MaxSeedCount = 50;

    /// <summary>
    /// The most days the Recommendation lookback window may span: the upper bound
    /// the settings page reflects for the lookback input. The engine enforces only
    /// the lower bound — a lookback window of at least one day.
    /// </summary>
    public const int MaxLookbackDays = 365;
}
