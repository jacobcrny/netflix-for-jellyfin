using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the Watched policy: which items are Watched
/// (any-user) or User-Watched (per user), and when each was last played, as
/// decided by <see cref="WatchedPolicy"/>. Pure records only — no Jellyfin
/// types or mocks are involved.
/// </summary>
public class WatchedPolicyTests
{
    [Fact]
    public void Compute_MarksACandidateWatchedWhenAUserPlayedIt()
    {
        var movie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var played = new DateTime(2026, 3, 1, 10, 30, 0, DateTimeKind.Utc);

        var state = WatchedPolicy.Compute(
            [movie],
            [],
            [new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: played)]);

        Assert.Contains(movie.Id, state.WatchedIds);
        Assert.Equal(played, state.LastPlayedById[movie.Id]);
    }

    [Fact]
    public void Compute_CountsPartialPlaybackAsWatched()
    {
        // Once anyone in the household has started a title, it is Watched for
        // everyone: a resume position or a play count without the completed flag
        // still counts as played.
        var resumed = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var playedThroughCount = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Series);

        var state = WatchedPolicy.Compute(
            [resumed, playedThroughCount],
            [],
            [
                new PlaybackRecord(resumed.Id, Played: false, PlayCount: 0, PlaybackPositionTicks: 12345, LastPlayedDate: null),
                new PlaybackRecord(playedThroughCount.Id, Played: false, PlayCount: 2, PlaybackPositionTicks: 0, LastPlayedDate: null),
            ]);

        Assert.Contains(resumed.Id, state.WatchedIds);
        Assert.Contains(playedThroughCount.Id, state.WatchedIds);
    }

    [Fact]
    public void Compute_RollsUpEpisodePlaybackToTheSeries()
    {
        // Jellyfin records playback on episodes rather than on the series
        // itself: one played episode makes the series Watched.
        var series = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Series);
        var episodeId = Guid.NewGuid();
        var played = new DateTime(2026, 5, 4, 20, 0, 0, DateTimeKind.Utc);

        var state = WatchedPolicy.Compute(
            [series],
            [new EpisodeRollup(episodeId, series.Id)],
            [new PlaybackRecord(episodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: played)]);

        Assert.Contains(series.Id, state.WatchedIds);
        Assert.DoesNotContain(episodeId, state.WatchedIds);
        Assert.Equal(played, state.LastPlayedById[series.Id]);
    }

    [Fact]
    public void Compute_DoesNotRollUpEpisodesOfNonCandidateSeries()
    {
        var episodeId = Guid.NewGuid();
        var otherSeriesId = Guid.NewGuid();

        var state = WatchedPolicy.Compute(
            [],
            [new EpisodeRollup(episodeId, otherSeriesId)],
            [new PlaybackRecord(episodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)]);

        Assert.Empty(state.WatchedIds);
    }

    [Fact]
    public void Compute_DoesNotRollUpEpisodesToNonSeriesCandidates()
    {
        // The rollup is episode→series: a candidate that is not a series never
        // receives rolled-up episode playback.
        var movie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var episodeId = Guid.NewGuid();

        var state = WatchedPolicy.Compute(
            [movie],
            [new EpisodeRollup(episodeId, movie.Id)],
            [new PlaybackRecord(episodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)]);

        Assert.DoesNotContain(movie.Id, state.WatchedIds);
    }

    [Fact]
    public void Compute_IgnoresRecordsWithoutAnyPlayback()
    {
        var movie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);

        var state = WatchedPolicy.Compute(
            [movie],
            [],
            [new PlaybackRecord(movie.Id, Played: false, PlayCount: 0, PlaybackPositionTicks: 0, LastPlayedDate: null)]);

        Assert.Empty(state.WatchedIds);
        Assert.Empty(state.LastPlayedById);
    }

    [Fact]
    public void Compute_KeepsTheMaximumLastPlayedAcrossUsers()
    {
        // One play by anyone in the household makes the item Watched for
        // everyone; the recency signal is the maximum across all users' records.
        var movie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var later = new DateTime(2026, 6, 2, 8, 0, 0, DateTimeKind.Utc);
        var earlier = new DateTime(2026, 5, 1, 22, 15, 0, DateTimeKind.Utc);

        var state = WatchedPolicy.Compute(
            [movie],
            [],
            [
                new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: later),
                new PlaybackRecord(movie.Id, Played: true, PlayCount: 3, PlaybackPositionTicks: 0, LastPlayedDate: earlier),
            ]);

        Assert.Equal(later, state.LastPlayedById[movie.Id]);
    }

    [Fact]
    public void Compute_KeepsTheMaximumLastPlayedAcrossEpisodes()
    {
        var series = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Series);
        var firstEpisodeId = Guid.NewGuid();
        var secondEpisodeId = Guid.NewGuid();
        var later = new DateTime(2026, 7, 10, 19, 45, 0, DateTimeKind.Utc);
        var earlier = new DateTime(2026, 7, 3, 21, 0, 0, DateTimeKind.Utc);

        var state = WatchedPolicy.Compute(
            [series],
            [new EpisodeRollup(firstEpisodeId, series.Id), new EpisodeRollup(secondEpisodeId, series.Id)],
            [
                new PlaybackRecord(firstEpisodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: later),
                new PlaybackRecord(secondEpisodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: earlier),
            ]);

        Assert.Equal(later, state.LastPlayedById[series.Id]);
    }

    [Fact]
    public void Compute_TreatsUnspecifiedTimestampsAsUtc()
    {
        // Jellyfin stores naive timestamps as UTC: an Unspecified value is
        // normalized to the same instant, tagged UTC, so recency compares soundly.
        var movie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var naive = new DateTime(2026, 8, 14, 9, 5, 0, DateTimeKind.Unspecified);

        var state = WatchedPolicy.Compute(
            [movie],
            [],
            [new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: naive)]);

        var stored = state.LastPlayedById[movie.Id];
        Assert.Equal(DateTimeKind.Utc, stored.Kind);
        Assert.Equal(new DateTime(2026, 8, 14, 9, 5, 0, DateTimeKind.Utc), stored);
    }

    [Fact]
    public void Compute_NormalizesLocalTimestampsToUtc()
    {
        var movie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var local = new DateTime(2026, 9, 1, 18, 30, 0, DateTimeKind.Local);

        var state = WatchedPolicy.Compute(
            [movie],
            [],
            [new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: local)]);

        var stored = state.LastPlayedById[movie.Id];
        Assert.Equal(DateTimeKind.Utc, stored.Kind);
        Assert.Equal(local.ToUniversalTime(), stored);
    }

    [Fact]
    public void Compute_LeavesLastPlayedUnknownWhenNoTimestampIsKnown()
    {
        // Playback without a timestamp is simply not recency-ranked; the engine
        // then skips such items as Seeds.
        var movie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);

        var state = WatchedPolicy.Compute(
            [movie],
            [],
            [new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)]);

        Assert.Contains(movie.Id, state.WatchedIds);
        Assert.Empty(state.LastPlayedById);
    }

    [Fact]
    public void ComputePerUser_ReturnsEachUsersOwnWatchedIds()
    {
        // A user's User-Watched set is derived from that user's own playback
        // records only: one user's playback never changes another user's set.
        var aliceMovie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var bobMovie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();

        var states = WatchedPolicy.ComputePerUser(
            [aliceMovie, bobMovie],
            [],
            new Dictionary<Guid, IEnumerable<PlaybackRecord>>
            {
                [aliceId] = [new PlaybackRecord(aliceMovie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)],
                [bobId] = [new PlaybackRecord(bobMovie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)],
            });

        var alice = Assert.Single(states, state => state.UserId == aliceId);
        Assert.Contains(aliceMovie.Id, alice.UserWatchedIds);
        Assert.DoesNotContain(bobMovie.Id, alice.UserWatchedIds);

        var bob = Assert.Single(states, state => state.UserId == bobId);
        Assert.Contains(bobMovie.Id, bob.UserWatchedIds);
        Assert.DoesNotContain(aliceMovie.Id, bob.UserWatchedIds);
    }

    [Fact]
    public void ComputePerUser_CountsPartialPlaybackAsUserWatched()
    {
        // The same counts-as-played rule applies per user: a resume position
        // or a play count without the completed flag still counts as played
        // for that user; a record without any playback is ignored.
        var resumed = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var playedThroughCount = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var notStarted = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var userId = Guid.NewGuid();

        var states = WatchedPolicy.ComputePerUser(
            [resumed, playedThroughCount, notStarted],
            [],
            new Dictionary<Guid, IEnumerable<PlaybackRecord>>
            {
                [userId] =
                [
                    new PlaybackRecord(resumed.Id, Played: false, PlayCount: 0, PlaybackPositionTicks: 12345, LastPlayedDate: null),
                    new PlaybackRecord(playedThroughCount.Id, Played: false, PlayCount: 2, PlaybackPositionTicks: 0, LastPlayedDate: null),
                    new PlaybackRecord(notStarted.Id, Played: false, PlayCount: 0, PlaybackPositionTicks: 0, LastPlayedDate: null),
                ],
            });

        var state = Assert.Single(states);
        Assert.Equal(userId, state.UserId);
        Assert.Contains(resumed.Id, state.UserWatchedIds);
        Assert.Contains(playedThroughCount.Id, state.UserWatchedIds);
        Assert.DoesNotContain(notStarted.Id, state.UserWatchedIds);
    }

    [Fact]
    public void ComputePerUser_RollsUpEpisodePlaybackPerUser()
    {
        // The episode-to-series rollup applies per user: a played episode
        // makes the series User-Watched for that user alone, with that
        // user's own last-played maximum across the episodes played.
        var series = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Series);
        var movie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var firstEpisodeId = Guid.NewGuid();
        var secondEpisodeId = Guid.NewGuid();
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var later = new DateTime(2026, 7, 10, 19, 45, 0, DateTimeKind.Utc);
        var earlier = new DateTime(2026, 7, 3, 21, 0, 0, DateTimeKind.Utc);

        var states = WatchedPolicy.ComputePerUser(
            [series, movie],
            [new EpisodeRollup(firstEpisodeId, series.Id), new EpisodeRollup(secondEpisodeId, series.Id)],
            new Dictionary<Guid, IEnumerable<PlaybackRecord>>
            {
                [aliceId] =
                [
                    new PlaybackRecord(firstEpisodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: earlier),
                    new PlaybackRecord(secondEpisodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: later),
                ],
                [bobId] = [new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)],
            });

        var alice = Assert.Single(states, state => state.UserId == aliceId);
        Assert.Contains(series.Id, alice.UserWatchedIds);
        Assert.DoesNotContain(firstEpisodeId, alice.UserWatchedIds);
        Assert.DoesNotContain(secondEpisodeId, alice.UserWatchedIds);
        Assert.Equal(later, alice.LastPlayedById[series.Id]);

        var bob = Assert.Single(states, state => state.UserId == bobId);
        Assert.Contains(movie.Id, bob.UserWatchedIds);
        Assert.DoesNotContain(series.Id, bob.UserWatchedIds);
    }

    [Fact]
    public void ComputePerUser_NormalizesTimestampsToUtc()
    {
        // Timestamp normalization applies per user: an Unspecified value is
        // treated as UTC (Jellyfin stores naive timestamps as UTC) and a Local
        // value is converted, each within its own user's state.
        var aliceMovie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var bobMovie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var naive = new DateTime(2026, 8, 14, 9, 5, 0, DateTimeKind.Unspecified);
        var local = new DateTime(2026, 9, 1, 18, 30, 0, DateTimeKind.Local);

        var states = WatchedPolicy.ComputePerUser(
            [aliceMovie, bobMovie],
            [],
            new Dictionary<Guid, IEnumerable<PlaybackRecord>>
            {
                [aliceId] = [new PlaybackRecord(aliceMovie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: naive)],
                [bobId] = [new PlaybackRecord(bobMovie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: local)],
            });

        var aliceStored = Assert.Single(states, state => state.UserId == aliceId).LastPlayedById[aliceMovie.Id];
        Assert.Equal(DateTimeKind.Utc, aliceStored.Kind);
        Assert.Equal(new DateTime(2026, 8, 14, 9, 5, 0, DateTimeKind.Utc), aliceStored);

        var bobStored = Assert.Single(states, state => state.UserId == bobId).LastPlayedById[bobMovie.Id];
        Assert.Equal(DateTimeKind.Utc, bobStored.Kind);
        Assert.Equal(local.ToUniversalTime(), bobStored);
    }

    [Fact]
    public void ComputePerUser_OmitsUsersWithoutQualifyingPlayback()
    {
        // Users with no qualifying playback records are absent from the
        // result: a user with no records at all, and a user whose records
        // carry no playback or sit outside the candidates.
        var movie = new WatchCandidate(Guid.NewGuid(), CategoryItemKind.Movie);
        var aliceId = Guid.NewGuid();
        var silentUserId = Guid.NewGuid();
        var irrelevantUserId = Guid.NewGuid();

        var states = WatchedPolicy.ComputePerUser(
            [movie],
            [],
            new Dictionary<Guid, IEnumerable<PlaybackRecord>>
            {
                [aliceId] = [new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)],
                [silentUserId] = [],
                [irrelevantUserId] =
                [
                    new PlaybackRecord(movie.Id, Played: false, PlayCount: 0, PlaybackPositionTicks: 0, LastPlayedDate: null),
                    new PlaybackRecord(Guid.NewGuid(), Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null),
                ],
            });

        var alice = Assert.Single(states);
        Assert.Equal(aliceId, alice.UserId);
    }
}
