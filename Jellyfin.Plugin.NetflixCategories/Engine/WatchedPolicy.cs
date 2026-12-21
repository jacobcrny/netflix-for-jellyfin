namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// An item a build run considers for Watched state.
/// </summary>
/// <param name="Id">Identifier of the library item.</param>
/// <param name="Kind">Item kind; only Series candidates receive the episode-to-series rollup.</param>
public sealed record WatchCandidate(Guid Id, CategoryItemKind Kind);

/// <summary>
/// Maps an episode to the series it belongs to, for the episode-to-series rollup.
/// </summary>
/// <param name="EpisodeId">Identifier of the episode whose playback is recorded.</param>
/// <param name="SeriesId">Identifier of the series the episode belongs to.</param>
public sealed record EpisodeRollup(Guid EpisodeId, Guid SeriesId);

/// <summary>
/// One Jellyfin user's playback facts for one item, as fetched by the adapter.
/// Partial/resumable playback is represented as a resume position or a play
/// count without the completed flag; the policy counts it as played.
/// </summary>
/// <param name="ItemId">Identifier of the played item — an episode or a candidate.</param>
/// <param name="Played">Whether playback is marked completed.</param>
/// <param name="PlayCount">Number of times the item has been played.</param>
/// <param name="PlaybackPositionTicks">Resume position in ticks; greater than zero for partial playback.</param>
/// <param name="LastPlayedDate">When the item was last played, if known.</param>
public sealed record PlaybackRecord(Guid ItemId, bool Played, int PlayCount, long PlaybackPositionTicks, DateTime? LastPlayedDate);

/// <summary>
/// Any-user Watched state for a build run: the ids of items at least one user has
/// played, plus each item's last-played timestamp (maximum across users and, for
/// series, across episodes) when known.
/// </summary>
/// <param name="WatchedIds">Ids of the Watched items.</param>
/// <param name="LastPlayedById">Last-played timestamp per item, normalized to UTC; items played without a timestamp are absent.</param>
public sealed record WatchedState(
    IReadOnlyCollection<Guid> WatchedIds,
    IReadOnlyDictionary<Guid, DateTime> LastPlayedById);

/// <summary>
/// One user's User-Watched state: the ids of items that user has played, plus
/// each item's last-played timestamp (maximum across that user's records and,
/// for series, across episodes) when known. Distinct from any-user
/// <see cref="WatchedState"/>: an item User-Watched by one user is not thereby
/// User-Watched by another.
/// </summary>
/// <param name="UserId">Identifier of the user the state belongs to.</param>
/// <param name="UserWatchedIds">Ids of the items the user has User-Watched.</param>
/// <param name="LastPlayedById">Last-played timestamp per item, normalized to UTC; items played without a timestamp are absent.</param>
public sealed record UserWatchedState(
    Guid UserId,
    IReadOnlyCollection<Guid> UserWatchedIds,
    IReadOnlyDictionary<Guid, DateTime> LastPlayedById);

/// <summary>
/// The Watched policy: turns playback records into any-user Watched state and
/// per-user User-Watched state. Pure — no Jellyfin types. Under any-user
/// semantics, one play by anyone in the household makes the item Watched for
/// everyone; under User-Watched semantics, only the user's own playback
/// counts, under the same counts-as-played rule and episode-to-series rollup.
/// </summary>
public static class WatchedPolicy
{
    /// <summary>
    /// Computes any-user Watched state for the candidate items: the ids of items at
    /// least one user has played, plus each item's last-played timestamp — the
    /// maximum across users and, for series, across episodes — normalized to UTC
    /// when known. Jellyfin 12.4 has no "played by any user" query, so play state
    /// is aggregated here from one batched user-data query per user.
    /// </summary>
    /// <param name="candidates">The items a build run considers for Watched state.</param>
    /// <param name="episodeRollups">Episode-to-series mappings for the rollup.</param>
    /// <param name="playbackRecords">Per-user playback records, one per user per item.</param>
    /// <returns>The any-user Watched state.</returns>
    public static WatchedState Compute(
        IReadOnlyCollection<WatchCandidate> candidates,
        IReadOnlyCollection<EpisodeRollup> episodeRollups,
        IEnumerable<PlaybackRecord> playbackRecords)
    {
        return ComputeWatchedState(candidates, episodeRollups, playbackRecords);
    }

    /// <summary>
    /// Computes per-user User-Watched state: for each user, the ids of items
    /// that user has played, plus each item's last-played timestamp — the
    /// maximum across that user's records and, for series, across episodes —
    /// normalized to UTC when known. Each user's set is derived from that
    /// user's own playback records only, under the same counts-as-played rule
    /// and episode-to-series rollup as the any-user computation; one user's
    /// playback never changes another user's set. Users with no qualifying
    /// playback records are absent from the result.
    /// </summary>
    /// <param name="candidates">The items a build run considers for User-Watched state.</param>
    /// <param name="episodeRollups">Episode-to-series mappings for the rollup.</param>
    /// <param name="recordsByUser">Playback records per user, one per user per item.</param>
    /// <returns>One state per user with qualifying playback, in user-id order.</returns>
    public static IReadOnlyCollection<UserWatchedState> ComputePerUser(
        IReadOnlyCollection<WatchCandidate> candidates,
        IReadOnlyCollection<EpisodeRollup> episodeRollups,
        IReadOnlyDictionary<Guid, IEnumerable<PlaybackRecord>> recordsByUser)
    {
        var states = new List<UserWatchedState>();
        foreach (var (userId, records) in recordsByUser.OrderBy(entry => entry.Key))
        {
            var state = ComputeWatchedState(candidates, episodeRollups, records);
            if (state.WatchedIds.Count == 0)
            {
                continue;
            }

            states.Add(new UserWatchedState(userId, state.WatchedIds, state.LastPlayedById));
        }

        return states;
    }

    /// <summary>
    /// Applies the counts-as-played rule and the episode-to-series rollup to
    /// one batch of playback records, producing any-user Watched state. The
    /// shared core of <see cref="Compute"/> and <see cref="ComputePerUser"/>.
    /// </summary>
    private static WatchedState ComputeWatchedState(
        IReadOnlyCollection<WatchCandidate> candidates,
        IReadOnlyCollection<EpisodeRollup> episodeRollups,
        IEnumerable<PlaybackRecord> playbackRecords)
    {
        var watched = new HashSet<Guid>();
        var lastPlayed = new Dictionary<Guid, DateTime>();
        var kindById = candidates.ToDictionary(candidate => candidate.Id, candidate => candidate.Kind);
        var seriesIdByEpisodeId = episodeRollups.ToDictionary(rollup => rollup.EpisodeId, rollup => rollup.SeriesId);

        foreach (var record in playbackRecords)
        {
            if (!CountsAsPlayback(record))
            {
                continue;
            }

            if (kindById.ContainsKey(record.ItemId))
            {
                MarkWatched(watched, lastPlayed, record.ItemId, record.LastPlayedDate);
                continue;
            }

            // Episode-to-series rollup: Jellyfin records playback on episodes
            // rather than on the series itself, so a played episode makes its
            // series Watched — but only when that series is a candidate.
            if (seriesIdByEpisodeId.TryGetValue(record.ItemId, out var seriesId)
                && kindById.TryGetValue(seriesId, out var seriesKind)
                && seriesKind == CategoryItemKind.Series)
            {
                MarkWatched(watched, lastPlayed, seriesId, record.LastPlayedDate);
            }
        }

        return new WatchedState(watched, lastPlayed);
    }

    /// <summary>
    /// Whether a playback record counts as played. Partial/resumable playback
    /// counts as played. This one rule feeds both watch semantics — the any-user
    /// Watched state and each user's User-Watched state — so a record that
    /// counts here counts under either.
    /// </summary>
    private static bool CountsAsPlayback(PlaybackRecord record)
    {
        return record.Played || record.PlayCount > 0 || record.PlaybackPositionTicks > 0;
    }

    /// <summary>
    /// Marks an item Watched and records its last-played timestamp as the maximum
    /// seen so far. Jellyfin stores naive timestamps as UTC; Local values are
    /// converted, Unspecified values are treated as UTC. Playback without a
    /// timestamp is simply not recency-ranked; the engine then skips such items
    /// as Seeds.
    /// </summary>
    private static void MarkWatched(
        HashSet<Guid> watched,
        Dictionary<Guid, DateTime> lastPlayed,
        Guid itemId,
        DateTime? lastPlayedDate)
    {
        watched.Add(itemId);
        if (lastPlayedDate is not { } played)
        {
            return;
        }

        var utc = played.Kind switch
        {
            DateTimeKind.Local => played.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(played, DateTimeKind.Utc),
            _ => played
        };

        if (!lastPlayed.TryGetValue(itemId, out var current) || utc > current)
        {
            lastPlayed[itemId] = utc;
        }
    }
}
