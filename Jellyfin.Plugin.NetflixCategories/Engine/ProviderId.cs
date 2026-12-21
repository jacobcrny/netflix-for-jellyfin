namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The external provider a <see cref="ProviderId"/> names.
/// </summary>
public enum ProviderKind
{
    /// <summary>The TVDb provider family.</summary>
    Tvdb,

    /// <summary>The Internet Movie Database provider family.</summary>
    Imdb,

    /// <summary>The Movie Database provider family.</summary>
    Tmdb,
}

/// <summary>
/// A typed provider-id: the provider-token/id pair Jellyfin embeds in item
/// names as a "{provider-id}" marker (e.g. "{tvdb-466439}"), normalized to its
/// wire format — lower-cased provider, trimmed id, e.g. "tvdb-466439" — and
/// typed here once. The poster clients and the <see cref="ProvenanceRegistry"/>
/// consume it; Recommendation Playlist plans deliberately carry none —
/// playlists have no poster chain.
/// </summary>
/// <param name="Kind">The external provider the id belongs to.</param>
/// <param name="Id">The provider's own identifier, verbatim (e.g. "466439", "tt0111161").</param>
public sealed record ProviderId(ProviderKind Kind, string Id)
{
    /// <summary>
    /// Parses the wire format: the part before the first dash is the provider,
    /// the part after it the id; both must be non-empty and the provider must be
    /// one of <see cref="ProviderKind"/>. Case-sensitive, mirroring the markers
    /// the engine extracts.
    /// </summary>
    /// <param name="wire">The candidate wire-format token; null or malformed yields false.</param>
    /// <param name="providerId">The parsed value when parsing succeeds; null otherwise.</param>
    /// <returns>True when the wire format parsed.</returns>
    public static bool TryParse(string? wire, out ProviderId? providerId)
    {
        providerId = null;
        if (string.IsNullOrWhiteSpace(wire))
        {
            return false;
        }

        var separator = wire.IndexOf('-');
        if (separator <= 0 || separator == wire.Length - 1)
        {
            return false;
        }

        var kind = wire[..separator] switch
        {
            "tvdb" => ProviderKind.Tvdb,
            "imdb" => ProviderKind.Imdb,
            "tmdb" => ProviderKind.Tmdb,
            _ => (ProviderKind?)null,
        };
        if (kind is null)
        {
            return false;
        }

        providerId = new ProviderId(kind.Value, wire[(separator + 1)..]);
        return true;
    }

    /// <summary>
    /// The wire format: lower-cased provider, dash, id verbatim (e.g.
    /// "tvdb-466439"). The inverse of <see cref="TryParse"/>.
    /// </summary>
    public string ToWire() => Kind switch
    {
        ProviderKind.Tvdb => "tvdb-" + Id,
        ProviderKind.Imdb => "imdb-" + Id,
        ProviderKind.Tmdb => "tmdb-" + Id,
        _ => throw new ArgumentOutOfRangeException(nameof(Kind)),
    };

    /// <summary>
    /// The wire format (see <see cref="ToWire"/>).
    /// </summary>
    public override string ToString() => ToWire();
}