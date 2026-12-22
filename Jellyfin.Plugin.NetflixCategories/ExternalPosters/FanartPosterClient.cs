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
    /// Finds a poster for a Seed from its provider ids: a Tvdb id looks up
    /// <c>/v3/tv/{id}</c> (tvposter), else an Imdb id looks up
    /// <c>/v3/movies/{id}</c> (movieposter). A TMDB id is not a Fanart lookup
    /// key, and a missing provider id has no Fanart v3 fuzzy search — both skip
    /// the source. The first English poster entry wins, else the first entry at
    /// all. Returns the poster bytes, or null when nothing resolves.
    /// </summary>
    /// <param name="tvdbProviderId">
    /// The Seed's Tvdb provider id, read from its library item at write time,
    /// or null.
    /// </param>
    /// <param name="imdbProviderId">
    /// The Seed's IMDb provider id, read from its library item at write time,
    /// or null — a TMDB-only Seed carries no Fanart lookup key.
    /// </param>
    /// <param name="apiKey">The Fanart personal API key; never logged.</param>
    /// <param name="logger">Logger for the sanitized rejection warning.</param>
    /// <param name="cancellationToken">Run cancellation token.</param>
    /// <returns>The poster bytes, or null when no poster resolves.</returns>
    public static async Task<byte[]?> FindPosterAsync(string? tvdbProviderId, string? imdbProviderId, string apiKey, ILogger logger, CancellationToken cancellationToken)
    {
        // Sanitized: never log the key or the request URL.
        void LogRejection(int statusCode)
        {
            if (statusCode is 401 or 403)
            {
                logger.LogWarning("Fanart.tv rejected the request (HTTP {StatusCode}); skipping the Fanart.tv poster source", statusCode);
            }
        }

        try
        {
            if (TryMapProvider(tvdbProviderId, imdbProviderId) is not { } mapping)
            {
                return null;
            }

            var url = $"{ApiBaseUrl}/{mapping.Endpoint}?api_key={apiKey}";
            var body = await PosterFetch.FetchAsync(url, cancellationToken, LogRejection).ConfigureAwait(false);
            if (body is null)
            {
                return null;
            }

            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty(mapping.PosterProperty, out var posters) || posters.ValueKind != JsonValueKind.Array)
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
                : await PosterFetch.FetchAsync(posterUrl, cancellationToken, LogRejection).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Any API, network, or parse failure simply yields no poster.
            return null;
        }
    }

    /// <summary>
    /// Maps the Seed's provider ids to the Fanart v3 endpoint and the
    /// response property carrying its posters — two real cases: a Tvdb id to
    /// the TV endpoint's <c>tvposter</c>, else an Imdb id to the movies
    /// endpoint's <c>movieposter</c>. Returns null when neither id is present:
    /// a TMDB id is not a Fanart lookup key, and Fanart v3 has no fuzzy name
    /// search — the source is then skipped.
    /// </summary>
    private static (string Endpoint, string PosterProperty)? TryMapProvider(string? tvdbProviderId, string? imdbProviderId)
    {
        if (!string.IsNullOrWhiteSpace(tvdbProviderId))
        {
            return ($"tv/{Uri.EscapeDataString(tvdbProviderId)}", "tvposter");
        }

        if (!string.IsNullOrWhiteSpace(imdbProviderId))
        {
            return ($"movies/{Uri.EscapeDataString(imdbProviderId)}", "movieposter");
        }

        // A TMDB id is not a Fanart lookup key, and Fanart v3 has no fuzzy
        // name search: without a Tvdb or IMDb id the source is skipped.
        return null;
    }
}
