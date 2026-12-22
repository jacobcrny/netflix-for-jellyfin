namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The shared member cap for a Managed Collection: the <see cref="CategoryEngine"/>
/// clamps its requested per-collection cap through this one rule. Distinct from
/// the Seed-count bound, which caps how many Recommendation Collections a single
/// run plans for, and from <see cref="RecommendationPlanner.RecommendationMemberCap"/>,
/// the Recommendation Collections' own fixed cap — the shared "Max items per
/// category" setting governs Managed Collections only (issue #48).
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
