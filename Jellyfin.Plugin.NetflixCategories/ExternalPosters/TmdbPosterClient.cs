using System.Text.Json;

namespace Jellyfin.Plugin.NetflixCategories.ExternalPosters;

/// <summary>
/// Resolves a Recommendation Collection's poster from The Movie Database (TMDB)
/// when the Seed's local poster is unavailable. The source is gated by the
/// plugin's optional <c>TmdbApiKey</c> configuration: with no key the caller
/// skips this client entirely. Resolution order: an exact provider-id lookup
/// via <c>/find</c> when the Seed carries a provider token, otherwise a
/// title+year search (TV first, then movie). The API key is never logged, and
/// no request URL — which embeds the key — is ever logged either.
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

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Total attempts per request: one retry on transient failures (5xx,
    /// timeout, network error). No retry on 4xx.
    /// </summary>
    private const int MaxAttempts = 2;

    /// <summary>
    /// Refuse to materialize response bodies (posters) larger than this.
    /// </summary>
    private const long MaxImageBytes = 10L * 1024 * 1024;

    // Shared for the process lifetime: HttpClient is thread-safe and meant to
    // be reused; per-request timeouts come from linked cancellation sources
    // instead of the client's own timeout.
    private static readonly HttpClient HttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Finds a poster for a Seed: an exact <c>/find</c> lookup when the provider
    /// token is present, otherwise (or when the lookup yields nothing) a
    /// title+year search. Returns the poster bytes, or null when nothing
    /// resolves — the caller then falls through to the next source.
    /// </summary>
    /// <param name="providerId">Normalized provider-id token (e.g. "tvdb-466439"), or null.</param>
    /// <param name="seedTitle">The Seed's display name, optionally carrying a "(YYYY)" year suffix.</param>
    /// <param name="apiKey">The configured TMDB API key; never logged.</param>
    /// <param name="cancellationToken">Run cancellation token.</param>
    /// <returns>The poster bytes, or null when no poster resolves.</returns>
    public static async Task<byte[]?> FindPosterAsync(string? providerId, string seedTitle, string apiKey, CancellationToken cancellationToken)
    {
        try
        {
            var posterPath = !string.IsNullOrWhiteSpace(providerId)
                ? await FindByProviderIdAsync(providerId!, apiKey, cancellationToken).ConfigureAwait(false)
                : null;

            posterPath ??= await SearchByTitleAsync(seedTitle, apiKey, cancellationToken).ConfigureAwait(false);

            return posterPath is null ? null : await FetchAsync(ImageBaseUrl + posterPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Any API, network, or parse failure simply yields no poster.
            return null;
        }
    }

    /// <summary>
    /// Exact provider-id lookup: <c>/find/{id}?external_source=…</c>, preferring
    /// movie hits over TV hits. The poster comes from the hit's dedicated images
    /// endpoint, falling back to the hit's own poster_path projection.
    /// </summary>
    private static async Task<string?> FindByProviderIdAsync(string providerId, string apiKey, CancellationToken cancellationToken)
    {
        // The token is normalized by the engine: "tvdb-466439", provider
        // lower-cased, id trimmed. Map it to TMDB's external_source vocabulary.
        var separator = providerId.IndexOf('-');
        if (separator <= 0 || separator == providerId.Length - 1)
        {
            return null;
        }

        var externalSource = providerId[..separator] switch
        {
            "tvdb" => "tvdb_id",
            "imdb" => "imdb_id",
            "tmdb" => "tmdb_id",
            _ => (string?)null,
        };
        if (externalSource is null)
        {
            return null;
        }

        var id = providerId[(separator + 1)..];
        var url = $"{ApiBaseUrl}/find/{Uri.EscapeDataString(id)}?external_source={externalSource}&api_key={apiKey}";
        var body = await FetchAsync(url, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        // Movies first, then TV: a provider token names one title, but the same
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
            var body = await FetchAsync(url, cancellationToken).ConfigureAwait(false);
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
            var body = await FetchAsync(url, cancellationToken).ConfigureAwait(false);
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

    /// <summary>
    /// GETs a URL and returns the response body, with a per-request timeout
    /// covering both the request and the body read, and one retry on transient
    /// failures (5xx, timeout, network error); no retry on 4xx. Bodies are
    /// refused when oversized or empty. Never logs the URL — it embeds the API
    /// key.
    /// </summary>
    private static async Task<byte[]?> FetchAsync(string url, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Per-request timeout via a linked source: the shared HttpClient
            // carries no timeout of its own, so a hung request can never
            // outlive this budget.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            try
            {
                using var response = await HttpClient.GetAsync(url, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode >= 500 && attempt < MaxAttempts)
                    {
                        continue;
                    }

                    return null;
                }

                if (response.Content.Headers.ContentLength > MaxImageBytes)
                {
                    return null;
                }

                var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
                return bytes.Length == 0 || bytes.Length > MaxImageBytes ? null : bytes;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The per-request timeout fired, not the caller: transient.
                if (attempt >= MaxAttempts)
                {
                    return null;
                }
            }
            catch (HttpRequestException)
            {
                if (attempt >= MaxAttempts)
                {
                    return null;
                }
            }
        }
    }
}
