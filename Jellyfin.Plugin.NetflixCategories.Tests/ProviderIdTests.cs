using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// Round-trip tests for the typed provider-id: the wire format ("tvdb-466439")
/// parses to the typed value it was formatted from and back, and anything
/// outside the format is rejected. No Jellyfin types or mocks are involved.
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
}