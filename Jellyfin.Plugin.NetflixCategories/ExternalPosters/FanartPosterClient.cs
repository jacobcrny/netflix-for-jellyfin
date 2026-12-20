using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.ExternalPosters;

/// <summary>
/// Resolves a Recommendation Collection's poster from Fanart.tv when the Seed's
/// local poster is unavailable and TMDB did not resolve one. The Fanart.tv API
/// key is not a plugin setting: it is auto-read — best-effort — from the
/// installed Fanart plugin's own configuration file
/// (<c>{DataPath}/plugins/configurations/Jellyfin.Plugin.Fanart.xml</c>, element
/// <c>PersonalApiKey</c>). When that plugin is absent, unreadable, or carries no
/// key, the source is skipped. The key is stripped of all whitespace before use
/// (the on-disk value carries stray whitespace the API rejects) and is never
/// logged — nor any request URL, which embeds the key.
/// </summary>
/// <remarks>
/// Every failure mode — missing key, network error, 4xx/5xx, timeout, unparseable
/// response — simply yields no poster; only genuine caller cancellation
/// propagates. A poster source can never fail the build task.
/// </remarks>
internal static class FanartPosterClient
{
    private const string ApiBaseUrl = "https://webservice.fanart.tv/v3";

    /// <summary>
    /// The Fanart plugin's configuration file name under the data path's
    /// plugins/configurations directory.
    /// </summary>
    private const string PluginConfigFileName = "Jellyfin.Plugin.Fanart.xml";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Total attempts per request: one retry on transient failures (5xx,
    /// timeout, network error). No retry on 401/403/404.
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
    /// Best-effort read of the Fanart plugin's personal API key from its
    /// configuration file. Any IO, parse, or validation failure yields null —
    /// the source is skipped, never failed. The key is stripped of all
    /// whitespace characters before it is returned; the key itself is never
    /// logged.
    /// </summary>
    /// <param name="pluginConfigurationsDirectory">
    /// The data path's plugins/configurations directory.
    /// </param>
    /// <param name="logger">Logger for the sanitized skip diagnostics.</param>
    /// <returns>The whitespace-stripped personal API key, or null when unavailable.</returns>
    public static string? ResolvePersonalApiKey(string pluginConfigurationsDirectory, ILogger logger)
    {
        try
        {
            var path = Path.Combine(pluginConfigurationsDirectory, PluginConfigFileName);
            if (!File.Exists(path))
            {
                // The Fanart plugin is not installed: nothing to read.
                logger.LogDebug("Fanart.tv plugin configuration not found; skipping the Fanart.tv poster source");
                return null;
            }

            var document = XDocument.Load(path);
            var key = document.Descendants("PersonalApiKey").FirstOrDefault()?.Value;
            if (string.IsNullOrWhiteSpace(key))
            {
                logger.LogDebug("Fanart.tv plugin configuration carries no personal API key; skipping the Fanart.tv poster source");
                return null;
            }

            // The on-disk value carries stray whitespace that the API rejects;
            // strip every whitespace character before use.
            return string.Concat(key.Where(c => !char.IsWhiteSpace(c)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            // Best-effort: an unreadable or unparseable Fanart configuration
            // simply skips the source.
            logger.LogDebug(ex, "Could not read the Fanart.tv plugin configuration; skipping the Fanart.tv poster source");
            return null;
        }
    }

    /// <summary>
    /// Finds a poster for a Seed from its provider id: <c>tvdb-…</c> looks up
    /// <c>/v3/tv/{id}</c> (tvposter), <c>imdb-…</c> looks up
    /// <c>/v3/movies/{id}</c> (movieposter). A <c>tmdb-…</c> token is not a
    /// Fanart lookup key, and a missing provider id has no Fanart v3 fuzzy
    /// search — both skip the source. The first English poster entry wins, else
    /// the first entry at all. Returns the poster bytes, or null when nothing
    /// resolves.
    /// </summary>
    /// <param name="providerId">Normalized provider-id token (e.g. "tvdb-466439"), or null.</param>
    /// <param name="apiKey">The Fanart personal API key; never logged.</param>
    /// <param name="logger">Logger for the sanitized rejection warning.</param>
    /// <param name="cancellationToken">Run cancellation token.</param>
    /// <returns>The poster bytes, or null when no poster resolves.</returns>
    public static async Task<byte[]?> FindPosterAsync(string? providerId, string apiKey, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            if (!TryMapProvider(providerId, out var endpoint, out var posterProperty))
            {
                return null;
            }

            var url = $"{ApiBaseUrl}/{endpoint}?api_key={apiKey}";
            var body = await FetchAsync(url, logger, cancellationToken).ConfigureAwait(false);
            if (body is null)
            {
                return null;
            }

            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty(posterProperty, out var posters) || posters.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            // Prefer the first English entry, else the first entry at all.
            JsonElement? chosen = null;
            foreach (var poster in posters.EnumerateArray())
            {
                chosen ??= poster;
                if (poster.TryGetProperty("lang", out var lang)
                    && lang.ValueKind == JsonValueKind.String
                    && string.Equals(lang.GetString(), "en", StringComparison.OrdinalIgnoreCase))
                {
                    chosen = poster;
                    break;
                }
            }

            if (chosen is null)
            {
                return null;
            }

            var chosenPoster = chosen.Value;
            if (chosenPoster.ValueKind != JsonValueKind.Object
                || !chosenPoster.TryGetProperty("url", out var urlElement)
                || urlElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var posterUrl = urlElement.GetString();
            return string.IsNullOrWhiteSpace(posterUrl)
                ? null
                : await FetchAsync(posterUrl, logger, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Any API, network, or parse failure simply yields no poster.
            return null;
        }
    }

    /// <summary>
    /// Maps a normalized provider-id token to a Fanart v3 endpoint and the
    /// response property carrying its posters.
    /// </summary>
    private static bool TryMapProvider(string? providerId, out string endpoint, out string posterProperty)
    {
        endpoint = string.Empty;
        posterProperty = string.Empty;

        if (string.IsNullOrWhiteSpace(providerId))
        {
            // Fanart v3 has no fuzzy name search: without a provider id the
            // source is skipped.
            return false;
        }

        var separator = providerId.IndexOf('-');
        if (separator <= 0 || separator == providerId.Length - 1)
        {
            return false;
        }

        var id = providerId[(separator + 1)..];
        switch (providerId[..separator])
        {
            case "tvdb":
                endpoint = $"tv/{Uri.EscapeDataString(id)}";
                posterProperty = "tvposter";
                return true;
            case "imdb":
                endpoint = $"movies/{Uri.EscapeDataString(id)}";
                posterProperty = "movieposter";
                return true;
            default:
                // tmdb-… ids are not Fanart lookup keys.
                return false;
        }
    }

    /// <summary>
    /// GETs a URL and returns the response body, with a per-request timeout
    /// covering both the request and the body read, and one retry on transient
    /// failures (5xx, timeout, network error); no retry on 401/403/404. A 401 or
    /// 403 logs one sanitized warning — never the key, never the request URL —
    /// and gives up. Bodies are refused when oversized or empty.
    /// </summary>
    private static async Task<byte[]?> FetchAsync(string url, ILogger logger, CancellationToken cancellationToken)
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
                    var statusCode = (int)response.StatusCode;
                    if (statusCode is 401 or 403)
                    {
                        // Sanitized: never log the key or the request URL.
                        logger.LogWarning("Fanart.tv rejected the request (HTTP {StatusCode}); skipping the Fanart.tv poster source", statusCode);
                        return null;
                    }

                    if (statusCode >= 500 && attempt < MaxAttempts)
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
