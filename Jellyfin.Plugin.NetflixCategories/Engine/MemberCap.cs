namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The shared member cap for a Managed Collection: both the <see cref="CategoryEngine"/>
/// and the <see cref="RecommendationPlanner"/> clamp their requested per-collection
/// cap through this one rule, so the two can never drift apart. Distinct from the
/// Seed-count bound, which caps how many Recommendation Collections a single run
/// plans for.
/// </summary>
public static class MemberCap
{
    /// <summary>
    /// The most members a Managed Collection may carry.
    /// </summary>
    public const int Max = 500;

    /// <summary>
    /// Clamps a requested member cap into the shared 1-<see cref="Max"/> range:
    /// a cap below one behaves as one, a cap above <see cref="Max"/> behaves as
    /// <see cref="Max"/>.
    /// </summary>
    public static int Clamp(int requested) => Math.Clamp(requested, 1, Max);
}
