namespace Jellyfin.Plugin.NetflixCategories.ExternalPosters;

/// <summary>
/// The shared fetch middle for the poster clients: one per-request timeout,
/// one retry policy, and one image-size guard behind every external poster
/// request, so a retry policy change lands once and a new provider copies
/// nothing. Each client keeps only its provider-specific lookups and feeds
/// every request through here.
/// </summary>
/// <remarks>
/// Failure semantics: a 5xx, timeout, or network error is retried once; any
/// other failure yields null. Bodies are refused when oversized or empty.
/// The URL is never logged — poster API URLs embed the API key.
/// </remarks>
internal static class PosterFetch
{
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
    /// GETs a URL and returns the response body, with a per-request timeout
    /// covering both the request and the body read, and one retry on transient
    /// failures (5xx, timeout, network error); no retry on 4xx. Bodies are
    /// refused when oversized or empty. Never logs the URL — it embeds the API
    /// key.
    /// </summary>
    /// <param name="url">The request URL.</param>
    /// <param name="cancellationToken">Run cancellation token; only genuine caller cancellation propagates.</param>
    /// <param name="onUnsuccessful">
    /// Optional hook invoked with the HTTP status code of every non-success
    /// response before the retry decision. It earns its place because this
    /// middle never logs the URL — it embeds the API key — yet a client must
    /// still surface sanitized diagnostics: FanartPosterClient (the sole
    /// caller) reports 401/403 auth rejections as a key-free warning through
    /// it, without this middle knowing any provider's vocabulary.
    /// </param>
    /// <returns>The response bytes, or null when the request failed or the body was refused.</returns>
    internal static async Task<byte[]?> FetchAsync(string url, CancellationToken cancellationToken, Action<int>? onUnsuccessful = null)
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
                    onUnsuccessful?.Invoke(statusCode);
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
