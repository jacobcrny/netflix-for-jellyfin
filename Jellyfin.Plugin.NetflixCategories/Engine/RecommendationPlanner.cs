using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure planner for per-user Recommendation Collections ("{User} — Because You Watched {Title}").
/// For each user: the unwatched pool is the items that user has not User-Watched;
/// Seeds are that user's recently User-Watched items within the lookback window,
/// ranked by the Qualifying Results they ground (pool items with a positive
/// similarity score that clear the rating bar); members are the Seed's Qualifying
/// Results, ranked by plugin-computed similarity (genre overlap plus shared
/// cast/crew persons). Its signatures contain no Jellyfin types.
/// </summary>
/// <remarks>
/// <para>
/// Similarity is a weighted overlap count computed from snapshot data only — no
/// Jellyfin-internal APIs, no external services: a candidate scores
/// <c>3 points per shared genre + 2 points per shared person</c>, matched
/// case-insensitively. Genres weigh more because they are the curated, reliable
/// signal; cast/crew overlap is a strong but sparser booster. Candidates scoring
/// zero are dropped: a Recommendation Collection must be grounded in its Seed,
/// not filled with arbitrary unwatched items.
/// </para>
/// <para>
/// The rating bar is decided per user, per pool: when no item in that user's
/// unwatched pool reaches 7.0, the rating requirement is waived for that user
/// and similarity alone decides Qualifying Results and membership. Another
/// user's playback is not this user's history: items only other users watched
/// stay in the pool. The planner logs on the optional <see cref="ILogger"/>:
/// one Information-level entry per waived user when the valve fires, and one
/// Debug line carrying the Nameless Item skip count when the input guard
/// drops items.
/// </para>
/// <para>
/// Ordering is deterministic so repeated runs are stable: users are processed in
/// user-id order; members are ranked by score descending, then by name
/// (case-insensitive), then by id; Seeds are ranked by Qualifying Result count
/// descending, then by last-played recency descending, then by name, then by id.
/// Seeds that ground no Qualifying Result are never planned — no empty
/// Recommendation Collection can escape the planner.
/// </para>
/// <para>
/// Seed selection groups by Genre Group (ADR 0003): a Seed's Genre Group is the
/// first genre of its genre list, matched case-insensitively, and an item with
/// no genre is never a Seed. The walk takes the first ranked Seed of each new
/// genre and stops at SeedCount distinct genres, so each user gets at most one
/// plan per genre, represented by that group's best-ranked Seed. Plans are named
/// "{User} — Because You Watched {SeedTitle}" from the user-id → display-name
/// map the caller supplies; members are capped at
/// <see cref="RecommendationMemberCap"/>, a planner constant — the shared
/// "Max items per category" setting governs Managed Collections only.
/// </para>
/// </remarks>
public static class RecommendationPlanner
{
    /// <summary>
    /// Points awarded per genre shared between a candidate and its Seed.
    /// </summary>
    private const int GenreWeight = 3;

    /// <summary>
    /// Points awarded per cast/crew person shared between a candidate and its Seed.
    /// </summary>
    private const int PersonWeight = 2;

    /// <summary>
    /// The Qualifying Result rating bar: a candidate must reach this community
    /// rating to ground a Seed or become a member. A planner constant, not a
    /// setting. Waived per user when nothing in that user's unwatched pool
    /// reaches the bar (the valve).
    /// </summary>
    private const float MinimumCommunityRating = 7.0f;

    /// <summary>
    /// The most members a Recommendation Collection may carry: a planner
    /// constant, deliberately not the shared "Max items per category" setting,
    /// which governs Managed Collections only (issue #48).
    /// </summary>
    public const int RecommendationMemberCap = 8;

    /// <summary>
    /// One candidate scored against a Seed: the item and its similarity score,
    /// above zero by construction. A Seed's Qualifying Results are scored once
    /// — <see cref="QualifyingResults"/> produces the list — and the scored
    /// list serves both consumers: Seed ranking counts it, member ordering
    /// orders it.
    /// </summary>
    /// <param name="Item">The scored candidate item.</param>
    /// <param name="Score">The candidate's similarity score against the Seed.</param>
    private readonly record struct ScoredCandidate(ItemSnapshot Item, int Score);

    /// <summary>
    /// Plans the Recommendation Collections for a run, per user.
    /// </summary>
    /// <param name="items">The candidate item snapshots (the whole library view the adapter gathered).</param>
    /// <param name="userStates">Per-user User-Watched state from the <see cref="WatchedPolicy.ComputePerUser"/>; users without a state get no plans.</param>
    /// <param name="settings">The Recommendation settings; a disabled setting yields an empty plan. SeedCount caps distinct Genre Groups, not raw Seeds.</param>
    /// <param name="userNames">User-id → display-name map the caller builds from the Jellyfin user manager; supplies the username prefix of each plan name. A user missing from the map — or carrying a null or whitespace-only name — gets the formatter's unprefixed fallback.</param>
    /// <param name="now">Current time: the reference for the lookback window.</param>
    /// <param name="logger">Optional logger: the run records the per-user rating-bar waiver at Information level when the valve fires for a user, and one Debug line carrying the Nameless Item skip count when the input guard drops items. Microsoft.Extensions.Logging only — the planner stays free of Jellyfin types.</param>
    /// <returns>One plan per Genre Group per user, users in user-id order and Seeds best-ranked first within each user, each with the Recommendation Collection name and ranked member ids.</returns>
    public static IReadOnlyList<RecommendationCollectionPlan> Plan(
        IEnumerable<ItemSnapshot> items,
        IReadOnlyCollection<UserWatchedState> userStates,
        RecommendationSettings settings,
        IReadOnlyDictionary<Guid, string> userNames,
        DateTime now,
        ILogger? logger = null)
    {
        if (!settings.Enabled)
        {
            // Feature off: plan nothing. Existing Recommendation Collections
            // are left untouched — their removal is a separate concern.
            return [];
        }

        // Materialize once: every user's sweep below reads this list, never the
        // lazy input. Names are stripped of trailing provider-ID metadata
        // suffixes ("{tvdb-…}", "{tmdb-…}", "{imdb-…}") in this input pass, so
        // Seed dedup, collection names, and member tie-breaks all see one clean
        // name per title. The post-clean IsNullOrWhiteSpace filter is the
        // Nameless Item guard: null, whitespace-only, and suffix-only names
        // are all dropped here, so a Nameless Item can never be a Seed, a
        // member, or a Qualifying Result — and a corrupted name can no
        // longer crash the run mid-way. One Debug line per run carries the
        // skip count; a healthy run stays silent.
        var cleaned = items.Select(CleanProviderIdSuffixes).ToList();
        var snapshot = cleaned.Where(item => !string.IsNullOrWhiteSpace(item.Name)).ToList();
        var skippedNamelessItems = cleaned.Count - snapshot.Count;
        if (skippedNamelessItems > 0)
        {
            logger?.LogDebug(
                "Skipped {SkippedNamelessItems} Nameless Item(s) with no usable name: a Nameless Item can never be a Seed or a member of a Recommendation Collection.",
                skippedNamelessItems);
        }

        // Users are processed in user-id order so repeated runs are stable,
        // whatever order the states arrive in.
        var plans = new List<RecommendationCollectionPlan>();
        foreach (var state in userStates.OrderBy(state => state.UserId))
        {
            plans.AddRange(PlanForUser(state, snapshot, settings, userNames, now, logger));
        }

        return plans;
    }

    /// <summary>
    /// Plans every Recommendation Collection for one user: decides the rating bar
    /// against the user's unwatched pool alone, selects that user's Genre Group
    /// representatives from that user's User-Watched state, and builds one plan
    /// per representative with the Recommendation Collection name and the Seed's ranked member ids.
    /// </summary>
    private static List<RecommendationCollectionPlan> PlanForUser(
        UserWatchedState state,
        List<ItemSnapshot> items,
        RecommendationSettings settings,
        IReadOnlyDictionary<Guid, string> userNames,
        DateTime now,
        ILogger? logger)
    {
        var userWatchedIds = state.UserWatchedIds.ToHashSet();

        // The unwatched pool is the items this user has not User-Watched.
        // Another user's playback is not this user's history: items only other
        // users watched stay in the pool. Seeds are User-Watched, so no Seed
        // ever lands in the pool, and this is the same pool members are drawn
        // from — each candidate Seed's Qualifying Results are scored against
        // it once, and the scored list doubles as the member-ordering input.
        var pool = items.Where(item => !userWatchedIds.Contains(item.Id)).ToList();

        // The rating bar is decided against this pool alone: waived when no
        // item in the pool reaches it — then similarity alone decides
        // Qualifying Results and membership for this user. The waiver is
        // one of the planner's two logging events: one Information entry
        // per waived user, alongside the Debug line carrying the Nameless
        // Item skip count in Plan.
        var ratingBarWaived = !pool.Any(item => item.CommunityRating >= MinimumCommunityRating);
        if (ratingBarWaived)
        {
            logger?.LogInformation(
                "User {UserId}: no item in the user's unwatched pool reaches community rating {MinimumCommunityRating}: the rating bar is waived for this user and similarity alone decides Qualifying Results.",
                state.UserId,
                MinimumCommunityRating);
        }

        var context = new UserPlanningContext(state, items, userWatchedIds, pool, ratingBarWaived);
        var seeds = SelectSeeds(context, settings, now);

        userNames.TryGetValue(state.UserId, out var displayName);
        return seeds
            .Select(seed => new RecommendationCollectionPlan(
                state.UserId,
                seed.Seed.Id,
                seed.Seed.Name,
                ProvenanceSource.RecommendationCollectionName(displayName, seed.Seed.Name),
                RankMembers(seed.QualifyingResults).Select(item => item.Id).ToList()))
            .ToList();
    }

    /// <summary>
    /// One user's planning state for the run: the user's User-Watched state,
    /// the cleaned item snapshots, the ids the user has User-Watched, the
    /// unwatched pool that recommended members are drawn from, and whether
    /// the rating bar is waived for this user. Bundles the per-user state the
    /// seed sweep reads so the sweep takes this context instead of five loose
    /// per-user parameters.
    /// </summary>
    /// <param name="State">The user's User-Watched state.</param>
    /// <param name="Items">The cleaned candidate item snapshots — the whole library view.</param>
    /// <param name="UserWatchedIds">The ids of the items this user has User-Watched.</param>
    /// <param name="Pool">The unwatched pool: the items this user has not User-Watched.</param>
    /// <param name="RatingBarWaived">Whether the rating bar is waived for this user's run.</param>
    private sealed record UserPlanningContext(
        UserWatchedState State,
        List<ItemSnapshot> Items,
        HashSet<Guid> UserWatchedIds,
        List<ItemSnapshot> Pool,
        bool RatingBarWaived);

    /// <summary>
    /// Returns a snapshot with trailing provider-ID metadata suffixes stripped from
    /// its name; the same instance when the name has no such suffix. A Nameless
    /// Item — a null or whitespace-only name — is returned untouched: the
    /// regex never receives a null, and the caller's post-clean filter drops
    /// the item. The stripping itself is the shared <see cref="ItemNameFilter"/>
    /// rule, so the planner and the ingestion guard can never drift apart.
    /// </summary>
    private static ItemSnapshot CleanProviderIdSuffixes(ItemSnapshot item)
    {
        if (string.IsNullOrWhiteSpace(item.Name))
        {
            return item;
        }

        var name = ItemNameFilter.CleanProviderIdSuffixes(item.Name);
        return name == item.Name ? item : item with { Name = name };
    }

    /// <summary>
    /// Picks one user's Seeds via the Genre Group walk (ADR 0003): the ranked
    /// Seed list is walked in order, taking the first Seed of each new genre
    /// and stopping at <paramref name="settings"/>.SeedCount distinct genres —
    /// SeedCount caps the variety, not the raw Seeds. Eligible Seeds are the
    /// items the user has User-Watched with a last-played timestamp for that
    /// user (from <paramref name="context"/>'s state) inside the lookback
    /// window (inclusive at the window's edge) and carrying at least one genre:
    /// a genre-less item is never a Seed. A Seed's Genre Group is the first
    /// genre of its genre list, compared case-insensitively; the best-ranked
    /// Seed of each group represents it. Ranking is by quality: a Seed's
    /// Qualifying Result count — the pool items its similarity would ground
    /// and that clear the rating bar (waived for the user when
    /// <paramref name="context"/> waives it) — descending, with last-played
    /// recency, name (case-insensitive), and id as deterministic tie-breaks.
    /// Seeds are also deduplicated by name (case-insensitive), keeping the
    /// best-ranked version: the collection name is derived from the Seed's name,
    /// so two Seeds sharing a name would otherwise plan the same Recommendation
    /// Collection twice. A Seed that grounds no Qualifying Result is dropped — a
    /// Recommendation Collection must be grounded in its Seed, so an ungrounded
    /// Seed would plan an empty collection.
    /// </summary>
    private static List<(ItemSnapshot Seed, List<ScoredCandidate> QualifyingResults)> SelectSeeds(
        UserPlanningContext context,
        RecommendationSettings settings,
        DateTime now)
    {
        var seedCount = Math.Clamp(settings.SeedCount, 1, ConfigurationDefaults.MaxSeedCount);
        var lookbackStart = now.AddDays(-Math.Max(settings.LookbackDays, 1));

        var ranked = context.Items
            .Where(item => context.UserWatchedIds.Contains(item.Id)
                && context.State.LastPlayedById.TryGetValue(item.Id, out var lastPlayed)
                && lastPlayed >= lookbackStart
                && !string.IsNullOrWhiteSpace(item.Name)
                && item.Genres.Count > 0)
            .Select(item => (
                Seed: item,
                QualifyingResults: QualifyingResults(item, context.Pool, context.RatingBarWaived)))
            .Where(scored => scored.QualifyingResults.Count > 0)
            .OrderByDescending(scored => scored.QualifyingResults.Count)
            .ThenByDescending(scored => context.State.LastPlayedById[scored.Seed.Id])
            .ThenBy(scored => scored.Seed.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(scored => scored.Seed.Id)
            .DistinctBy(scored => scored.Seed.Name, StringComparer.OrdinalIgnoreCase);

        // The Genre Group walk: first Seed of each new genre in ranked order,
        // stopping at SeedCount distinct genres. Ranked Seeds that lose the
        // dedup are simply not planned (ADR 0003).
        var representatives = new List<(ItemSnapshot Seed, List<ScoredCandidate> QualifyingResults)>();
        var seenGenres = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scored in ranked)
        {
            if (seenGenres.Add(scored.Seed.Genres.First()))
            {
                representatives.Add(scored);
                if (representatives.Count == seedCount)
                {
                    break;
                }
            }
        }

        return representatives;
    }

    /// <summary>
    /// Returns a Seed's Qualifying Results as scored candidates: the pool items
    /// whose similarity against the Seed scores above zero and that clear the
    /// rating bar (waived for the user when <paramref name="ratingBarWaived"/>).
    /// Scored once per Seed: Seed ranking counts the list, member ordering
    /// orders it and takes the cap.
    /// </summary>
    private static List<ScoredCandidate> QualifyingResults(ItemSnapshot seed, List<ItemSnapshot> candidates, bool ratingBarWaived)
    {
        var seedGenres = new HashSet<string>(seed.Genres, StringComparer.OrdinalIgnoreCase);
        var seedPersons = new HashSet<string>(seed.Persons ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        return candidates
            .Select(candidate => new ScoredCandidate(candidate, Score(seedGenres, seedPersons, candidate)))
            .Where(scored => scored.Score > 0 && MeetsTheRatingBar(scored.Item, ratingBarWaived))
            .ToList();
    }

    /// <summary>
    /// Whether a candidate clears the Qualifying Result rating bar: rated at or
    /// above <see cref="MinimumCommunityRating"/>, or the bar is waived for the
    /// user. Unrated candidates never clear an active bar.
    /// </summary>
    private static bool MeetsTheRatingBar(ItemSnapshot candidate, bool ratingBarWaived) =>
        ratingBarWaived || candidate.CommunityRating >= MinimumCommunityRating;

    /// <summary>
    /// Orders a Seed's scored Qualifying Results into the Recommendation
    /// Collection's members, capped at <see cref="RecommendationMemberCap"/>:
    /// score descending, then name (case-insensitive), then id. The scoring and
    /// the rating-bar filter happened once per Seed in <see cref="QualifyingResults"/>.
    /// </summary>
    private static List<ItemSnapshot> RankMembers(List<ScoredCandidate> qualifyingResults) =>
        qualifyingResults
            .OrderByDescending(scored => scored.Score)
            .ThenBy(scored => scored.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(scored => scored.Item.Id)
            .Select(scored => scored.Item)
            .Take(RecommendationMemberCap)
            .ToList();

    /// <summary>
    /// Weighted overlap score: 3 points per shared genre plus 2 points per shared
    /// cast/crew person, matched case-insensitively.
    /// </summary>
    private static int Score(HashSet<string> seedGenres, HashSet<string> seedPersons, ItemSnapshot candidate)
    {
        var sharedGenres = candidate.Genres.Count(genre => seedGenres.Contains(genre));
        var candidatePersons = candidate.Persons ?? Array.Empty<string>();
        var sharedPersons = candidatePersons.Count(person => seedPersons.Contains(person));

        return sharedGenres * GenreWeight + sharedPersons * PersonWeight;
    }
}
