using System.Text.Json;

namespace Jellyfin.Plugin.NetflixCategories.ExternalPosters;

/// <summary>
/// Resolves a Recommendation Collection's poster from The Movie Database (TMDB)
/// when the Seed's local poster is unavailable. The source is gated by the
/// plugin's optional <c>TmdbApiKey</c> configuration: with no key the caller
/// skips this client entirely. Resolution order: an exact provider-id lookup
/// via <c>/find</c> when the Seed carries a provider id — its TMDB id first,
/// else its IMDb id, else its Tvdb id — otherwise a title+year search (TV
/// first, then movie). The API key is never logged, and no request URL — which
/// embeds the key — is ever logged either.
/// </summary>
/// <remarks>
/// Every failure mode — missing key, network error, 4xx/5xx, timeout, unparseable
/// response — simply yields no poster; only genuine caller cancellation
/// propagates. A poster source can never fail the build task.
/// </remarks>
internal static class TmdbPosterClient
{
    private const string ApiBaseUrl = "https://api.themoviedb.org/3";
    private const string ImageBaseUrl = "https://image.tmdb.org/t/p/w500";

    /// <summary>
    /// Width of the w500 image size class the client requests.
    /// </summary>
    internal const int PosterWidth = 500;

    /// <summary>
    /// Height of the w500 image size class the client requests (2:3 poster).
    /// </summary>
    internal const int PosterHeight = 750;

    /// <summary>
    /// Finds a poster for a Seed: an exact <c>/find</c> lookup when a provider
    /// id is present — the TMDB id first, else the IMDb id, else the Tvdb id —
    /// otherwise (or when the lookup yields nothing) a title+year search.
    /// Returns the poster bytes, or null when nothing resolves — the caller
    /// then falls through to the next source.
    /// </summary>
    /// <param name="tmdbProviderId">The Seed's TMDB provider id, read from its library item at write time, or null.</param>
    /// <param name="imdbProviderId">The Seed's IMDb provider id, read from its library item at write time, or null.</param>
    /// <param name="tvdbProviderId">The Seed's Tvdb provider id, read from its library item at write time, or null.</param>
    /// <param name="seedTitle">The Seed's display name, optionally carrying a "(YYYY)" year suffix.</param>
    /// <param name="apiKey">The configured TMDB API key; never logged.</param>
    /// <param name="cancellationToken">Run cancellation token.</param>
    /// <returns>The poster bytes, or null when no poster resolves.</returns>
    public static async Task<byte[]?> FindPosterAsync(string? tmdbProviderId, string? imdbProviderId, string? tvdbProviderId, string seedTitle, string apiKey, CancellationToken cancellationToken)
    {
        try
        {
            var posterPath = await FindByProviderIdAsync(tmdbProviderId, imdbProviderId, tvdbProviderId, apiKey, cancellationToken).ConfigureAwait(false);

            posterPath ??= await SearchByTitleAsync(seedTitle, apiKey, cancellationToken).ConfigureAwait(false);

            return posterPath is null ? null : await PosterFetch.FetchAsync(ImageBaseUrl + posterPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Any API, network, or parse failure simply yields no poster.
            return null;
        }
    }

    /// <summary>
    /// Exact provider-id lookup: <c>/find/{id}?external_source=…</c>, preferring
    /// the Seed's TMDB id (TMDB's own identifier) over its IMDb id, then its
    /// Tvdb id, and movie hits over TV hits. The poster comes from the hit's
    /// dedicated images endpoint, falling back to the hit's own poster_path
    /// projection.
    /// </summary>
    private static async Task<string?> FindByProviderIdAsync(string? tmdbProviderId, string? imdbProviderId, string? tvdbProviderId, string apiKey, CancellationToken cancellationToken)
    {
        // The provider ids arrive verbatim from the Seed's library item's
        // ProviderIds, read at write time; map the preferred one to TMDB's
        // external_source vocabulary, id verbatim.
        var (externalSource, providerIdValue) = !string.IsNullOrWhiteSpace(tmdbProviderId)
            ? ("tmdb_id", tmdbProviderId)
            : !string.IsNullOrWhiteSpace(imdbProviderId)
                ? ("imdb_id", imdbProviderId)
                : !string.IsNullOrWhiteSpace(tvdbProviderId)
                    ? ("tvdb_id", tvdbProviderId)
                    : ((string?)null, null);
        if (providerIdValue is null)
        {
            return null;
        }

        var url = $"{ApiBaseUrl}/find/{Uri.EscapeDataString(providerIdValue)}?external_source={externalSource}&api_key={apiKey}";
        var body = await PosterFetch.FetchAsync(url, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        // Movies first, then TV: a provider id names one title, but the same
        // id can appear in both result families; the first family with a usable
        // hit wins.
        foreach (var (property, mediaType) in new[] { ("movie_results", "movie"), ("tv_results", "tv") })
        {
            if (!root.TryGetProperty(property, out var results) || results.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var hit in results.EnumerateArray())
            {
                var posterPath = await ResolveHitPosterAsync(mediaType, hit, apiKey, cancellationToken).ConfigureAwait(false);
                if (posterPath is not null)
                {
                    return posterPath;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves one /find hit's poster: the dedicated images endpoint first
    /// (covers posters the summary projection omits), falling back to the hit's
    /// own poster_path.
    /// </summary>
    private static async Task<string?> ResolveHitPosterAsync(string mediaType, JsonElement hit, string apiKey, CancellationToken cancellationToken)
    {
        if (hit.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number)
        {
            var url = $"{ApiBaseUrl}/{mediaType}/{id.GetRawText()}/images?include_image_language=en,null&api_key={apiKey}";
            var body = await PosterFetch.FetchAsync(url, cancellationToken).ConfigureAwait(false);
            if (body is not null)
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.TryGetProperty("posters", out var posters) && posters.ValueKind == JsonValueKind.Array)
                {
                    foreach (var poster in posters.EnumerateArray())
                    {
                        if (poster.TryGetProperty("file_path", out var filePath) && filePath.ValueKind == JsonValueKind.String)
                        {
                            var path = filePath.GetString();
                            if (!string.IsNullOrWhiteSpace(path))
                            {
                                return path;
                            }
                        }
                    }
                }
            }
        }

        if (hit.TryGetProperty("poster_path", out var posterPath) && posterPath.ValueKind == JsonValueKind.String)
        {
            var path = posterPath.GetString();
            if (!string.IsNullOrWhiteSpace(path))
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>
    /// Title+year search: <c>/search/tv</c> (filtered by first_air_date_year)
    /// then <c>/search/movie</c> (filtered by year). The first result carrying a
    /// poster_path wins.
    /// </summary>
    private static async Task<string?> SearchByTitleAsync(string seedTitle, string apiKey, CancellationToken cancellationToken)
    {
        // Seed titles carry an optional "(YYYY)" year suffix — the engine
        // already stripped provider-id markers — which disambiguates remakes
        // and same-title reboots.
        var match = System.Text.RegularExpressions.Regex.Match(seedTitle, @"^(?<title>.+?)\s*\((?<year>\d{4})\)\s*$");
        var title = (match.Success ? match.Groups["title"].Value : seedTitle).Trim();
        var year = match.Success ? match.Groups["year"].Value : null;
        if (title.Length == 0)
        {
            return null;
        }

        var tvYearFilter = year is null ? string.Empty : $"&first_air_date_year={year}";
        var movieYearFilter = year is null ? string.Empty : $"&year={year}";
        foreach (var url in new[]
        {
            $"{ApiBaseUrl}/search/tv?query={Uri.EscapeDataString(title)}{tvYearFilter}&api_key={apiKey}",
            $"{ApiBaseUrl}/search/movie?query={Uri.EscapeDataString(title)}{movieYearFilter}&api_key={apiKey}",
        })
        {
            var body = await PosterFetch.FetchAsync(url, cancellationToken).ConfigureAwait(false);
            if (body is null)
            {
                continue;
            }

            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var result in results.EnumerateArray())
                {
                    if (result.TryGetProperty("poster_path", out var posterPath) && posterPath.ValueKind == JsonValueKind.String)
                    {
                        var path = posterPath.GetString();
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            return path;
                        }
                    }
                }
            }
        }

        return null;
    }
}
