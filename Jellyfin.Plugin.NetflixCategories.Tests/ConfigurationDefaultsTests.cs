using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// Characterization of the shared numeric configuration defaults and caps — the
/// one source of truth the settings page reflects through the plugin configuration
/// API, the engine clamps through, and the carry-over tests read. The pinned
/// numbers are the spec's: changing one here is a tuning change, not a
/// de-duplication, and must be decided deliberately.
/// </summary>
public class ConfigurationDefaultsTests
{
    [Fact]
    public void ConfigurationDefaults_MatchTheSpec()
    {
        Assert.Equal(50, ConfigurationDefaults.DefaultMaxItemsPerCategory);
        Assert.Equal(50, ConfigurationDefaults.MaxSeedCount);
        Assert.Equal(365, ConfigurationDefaults.MaxLookbackDays);
    }

    [Fact]
    public void DefaultMaxItemsPerCategory_SitsInsideTheSharedMemberCap()
    {
        // The default per-category member count is a requested cap, so it must be
        // reachable under the shared Member Cap the engine clamps through — the
        // default and the cap can never drift into contradiction.
        Assert.True(
            ConfigurationDefaults.DefaultMaxItemsPerCategory <= MemberCap.Max,
            $"The default Max Items Per Category ({ConfigurationDefaults.DefaultMaxItemsPerCategory}) exceeds the shared member cap ({MemberCap.Max}).");
    }
}
