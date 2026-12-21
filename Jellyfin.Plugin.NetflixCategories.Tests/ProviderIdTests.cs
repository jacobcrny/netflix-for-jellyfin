using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// Round-trip tests for the typed provider-id: the wire format ("tvdb-466439")
/// parses to the typed value it was formatted from and back, anything outside
/// the format is rejected, and the values the <see cref="RecommendationPlanner"/>
/// extracts from raw Seed names round-trip through the wire format unchanged.
/// No Jellyfin types or mocks are involved.
/// </summary>
public class ProviderIdTests
{
    [Fact]
    public void TryParse_ProducesTheTypedValueForEachProvider()
    {
        Assert.True(ProviderId.TryParse("tvdb-466439", out var tvdb));
        Assert.Equal(new ProviderId(ProviderKind.Tvdb, "466439"), tvdb);

        Assert.True(ProviderId.TryParse("imdb-tt0111161", out var imdb));
        Assert.Equal(new ProviderId(ProviderKind.Imdb, "tt0111161"), imdb);

        Assert.True(ProviderId.TryParse("tmdb-329865", out var tmdb));
        Assert.Equal(new ProviderId(ProviderKind.Tmdb, "329865"), tmdb);
    }

    [Theory]
    [InlineData("tvdb-466439")]
    [InlineData("imdb-tt0111161")]
    [InlineData("tmdb-329865")]
    [InlineData("tvdb-12-34")]
    public void ToWire_RoundTripsTheParsedValue(string wire)
    {
        Assert.True(ProviderId.TryParse(wire, out var providerId));

        // The part before the first dash is the provider; the rest is the id,
        // verbatim — so re-formatting reproduces the wire format exactly.
        Assert.Equal(wire, providerId!.ToWire());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("tvdb")]
    [InlineData("tvdb-")]
    [InlineData("-466439")]
    [InlineData("rotten-466439")]
    [InlineData("TVDB-466439")]
    public void TryParse_RejectsAnythingOutsideTheWireFormat(string? wire)
    {
        Assert.False(ProviderId.TryParse(wire, out var providerId));
        Assert.Null(providerId);
    }

    [Fact]
    public void ToString_UsesTheWireFormat()
    {
        Assert.True(ProviderId.TryParse("tvdb-466439", out var providerId));

        Assert.Equal("tvdb-466439", providerId!.ToString());
    }

    private static readonly DateTime Now = new(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);

    private static ItemSnapshot Item(string name, DateTime lastPlayed, string[]? genres = null, bool watched = true) => new(
        Guid.NewGuid(),
        CategoryItemKind.Movie,
        name,
        genres ?? [],
        [],
        null,
        new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        null,
        watched,
        lastPlayed);

    [Fact]
    public void ExtractedProviderId_RoundTripsThroughTheWireFormat()
    {
        // The extraction logic that produces provider ids is the
        // RecommendationPlanner: a raw name's trailing "{provider-id}" marker
        // becomes the plan's typed value, normalized — "{tvdb - 466439}" and
        // "{tvdb-466439}" agree — and the value's wire format parses back to
        // the same value. Each Seed needs a Qualifying Result (an unwatched
        // title sharing its genre — the rating bar is waived library-wide for
        // the run because no fixture item carries a community rating) to be
        // planned at all.
        var normalized = Item("Title (2026) {tvdb - 466439}", Now.AddHours(-1), ["Drama"]);
        var verbatim = Item("Other Title {tvdb-466439}", Now.AddHours(-2), ["Drama"]);
        var match = Item("Match", Now, ["Drama"], watched: false);

        var plans = RecommendationPlanner.Plan(
            [normalized, verbatim, match],
            new RecommendationSettings(Enabled: true, SeedCount: 5, LookbackDays: 30),
            500,
            Now);

        Assert.Equal(2, plans.Count);
        Assert.All(plans, plan =>
        {
            Assert.NotNull(plan.ProviderId);
            Assert.Equal("tvdb-466439", plan.ProviderId!.ToWire());
            Assert.True(ProviderId.TryParse(plan.ProviderId.ToWire(), out var reparsed));
            Assert.Equal(plan.ProviderId, reparsed);
        });
    }

    [Fact]
    public void ExtractedProviderId_IsNullWhenTheNameCarriesNoMarker()
    {
        var plain = Item("Title", Now.AddHours(-1), ["Drama"]);
        var match = Item("Match", Now, ["Drama"], watched: false);

        var plan = Assert.Single(RecommendationPlanner.Plan(
            [plain, match],
            new RecommendationSettings(Enabled: true, SeedCount: 5, LookbackDays: 30),
            500,
            Now));

        Assert.Null(plan.ProviderId);
    }
}