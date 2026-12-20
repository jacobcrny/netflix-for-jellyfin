using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the cleanup-candidacy seam: which Managed
/// Collections are Orphaned Collection candidates. Which Categories take part in
/// a run is pinned at the <see cref="ManagedCollectionPlanner"/> seam instead.
/// Pure snapshots only — no Jellyfin types or mocks are involved.
/// </summary>
public class CategoryEligibilityTests
{
    private static CategorySnapshot Category(string name, bool enabled = true) => new(name, enabled);

    [Fact]
    public void IsCleanupCandidate_IsFalseWhileTheCategoryExists()
    {
        var categories = new[] { Category("New Releases"), Category("Horror") };

        Assert.False(CategoryEligibility.IsCleanupCandidate(categories, "Horror"));
    }

    [Fact]
    public void IsCleanupCandidate_IsFalseForADisabledCategory()
    {
        // A Disabled Category is frozen: it still exists in configuration, so its
        // Managed Collection must never become a cleanup candidate.
        var categories = new[] { Category("New Releases", enabled: false), Category("Horror", enabled: false) };

        Assert.False(CategoryEligibility.IsCleanupCandidate(categories, "New Releases"));
        Assert.False(CategoryEligibility.IsCleanupCandidate(categories, "Horror"));
    }

    [Fact]
    public void IsCleanupCandidate_IsTrueOnceTheCategoryIsRemoved()
    {
        var categories = new[] { Category("New Releases") };

        Assert.True(CategoryEligibility.IsCleanupCandidate(categories, "Horror"));
    }

    [Fact]
    public void IsCleanupCandidate_IsTrueWhenNoCategoriesAreConfigured()
    {
        Assert.True(CategoryEligibility.IsCleanupCandidate([], "New Releases"));
    }

    [Fact]
    public void IsCleanupCandidate_MatchesCategoryNamesCaseInsensitively()
    {
        var categories = new[] { Category("Horror") };

        Assert.False(CategoryEligibility.IsCleanupCandidate(categories, "horror"));
    }
}
