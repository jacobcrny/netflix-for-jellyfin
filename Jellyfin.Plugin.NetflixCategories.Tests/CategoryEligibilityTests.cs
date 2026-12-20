using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the run-eligibility seam: which Categories take
/// part in a run, and which Managed Collections are cleanup candidates. Pure
/// snapshots only — no Jellyfin types or mocks are involved.
/// </summary>
public class CategoryEligibilityTests
{
    private static CategorySnapshot Category(string name, bool enabled = true) => new(name, enabled);

    [Fact]
    public void GetEligible_KeepsEnabledCategoriesInConfigurationOrder()
    {
        var first = Category("New Releases");
        var disabled = Category("Trending Now", enabled: false);
        var last = Category("Horror");

        var eligible = CategoryEligibility.GetEligible([first, disabled, last]);

        Assert.Equal([first, last], eligible);
    }

    [Fact]
    public void GetEligible_DropsDisabledCategories()
    {
        var eligible = CategoryEligibility.GetEligible([Category("New Releases", enabled: false), Category("Horror", enabled: false)]);

        Assert.Empty(eligible);
    }

    [Fact]
    public void GetEligible_KeepsAllCategoriesWhenAllAreEnabled()
    {
        var categories = new[] { Category("New Releases"), Category("Horror"), Category("Dramas") };

        var eligible = CategoryEligibility.GetEligible(categories);

        Assert.Equal(categories, eligible);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void IsEligible_ReflectsTheEnabledFlag(bool enabled, bool expected)
    {
        Assert.Equal(expected, CategoryEligibility.IsEligible(Category("New Releases", enabled)));
    }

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
