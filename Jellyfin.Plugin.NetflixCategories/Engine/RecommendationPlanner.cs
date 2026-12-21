using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure planner for Recommendation Collections ("Because You Watched {Title}").
/// Picks Seeds — Watched items inside a lookback window, ranked by how many
/// Qualifying Results (unwatched items with a positive similarity score and a
/// community rating of at least 7.0) they ground — scores unwatched candidates
/// by plugin-computed similarity (genre overlap plus shared cast/crew persons),
/// and produces one plan per Seed. Its signatures contain no Jellyfin types.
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
/// The rating bar is decided once per run and applies library-wide: when no
/// unwatched item in the library reaches 7.0, the rating requirement is waived
/// for the run and similarity alone decides Qualifying Results and membership.
/// The waiver is the planner's one logging event, recorded at Information
/// level on the optional <see cref="ILogger"/>.
/// </para>
/// <para>
/// Ordering is deterministic so repeated runs are stable: members are ranked by
/// score descending, then by name (case-insensitive), then by id; Seeds are
/// ranked by Qualifying Result count descending, then by last-played recency
/// descending, then by name, then by id. Seeds that ground no Qualifying
/// Result are never planned — no empty collection can escape the planner.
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
    /// setting. Waived library-wide for a run when no unwatched item in the
    /// library reaches the bar (the valve).
    /// </summary>
    private const float MinimumCommunityRating = 7.0f;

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
    /// Plans the Recommendation Collections for a run.
    /// </summary>
    /// <param name="items">The candidate item snapshots (the whole library view the adapter gathered).</param>
    /// <param name="settings">The Recommendation Collections settings; a disabled setting yields an empty plan.</param>
    /// <param name="maxItemsPerCategory">The global per-collection cap, clamped by <see cref="MemberCap.Clamp"/> — the same shared cap <see cref="CategoryEngine.SelectMatches"/> applies.</param>
    /// <param name="now">Current time: the reference for the lookback window.</param>
    /// <param name="logger">Optional logger: the run records the library-wide rating-bar waiver at Information level when the valve fires. Microsoft.Extensions.Logging only — the planner stays free of Jellyfin types.</param>
    /// <returns>One plan per Seed, best-ranked Seed first, each with its collection name and ranked member ids.</returns>
    public static IReadOnlyList<RecommendationCollectionPlan> Plan(
        IEnumerable<ItemSnapshot> items,
        RecommendationSettings settings,
        int maxItemsPerCategory,
        DateTime now,
        ILogger? logger = null)
    {
        if (!settings.Enabled)
        {
            // Feature off: plan nothing. Existing Recommendation Collections are
            // left untouched — cleanup of aged-out Seeds is a separate concern.
            return [];
        }

        // Materialize once: every sweep below reads this list, never the lazy
        // input. One sweep picks the Seeds and scores each candidate Seed's
        // Qualifying Results against the unwatched pool; each plan then orders
        // that scored list into members. Names are stripped of trailing
        // provider-ID metadata suffixes ("{tvdb-…}", "{tmdb-…}", "{imdb-…}")
        // in this input pass, so Seed dedup, collection names, and member
        // tie-breaks all see one clean name per title.
        var snapshot = items.Select(CleanProviderIdSuffixes).ToList();

        // Provider-id extraction reads the RAW names before the strip pass: the
        // typed provider-id rides the plan so the adapter can resolve an
        // external poster for a Seed even after the item is gone from the
        // library. Keyed by item id; a duplicate id simply overwrites.
        var providerIds = new Dictionary<Guid, ProviderId?>();
        foreach (var item in items)
        {
            providerIds[item.Id] = ExtractProviderId(item.Name);
        }

        // The rating bar is decided once per run and applies library-wide:
        // waived when no unwatched item in the library reaches it — then
        // similarity alone decides Qualifying Results and membership. The
        // waiver is the planner's one logging event.
        var ratingBarWaived = !snapshot.Any(item => !item.Watched && item.CommunityRating >= MinimumCommunityRating);
        if (ratingBarWaived)
        {
            logger?.LogInformation(
                "No unwatched item in the library reaches community rating {MinimumCommunityRating}: the rating bar is waived for this run and similarity alone decides Qualifying Results.",
                MinimumCommunityRating);
        }

        // Seed selection scores each candidate Seed's Qualifying Results
        // against the unwatched pool once; the scored lists ride along, so
        // member ordering never re-scores. The pool is unwatched-only and
        // Seeds are Watched, so members exclude Watched items and every
        // Seed — no Recommendation Collection ever recommends a title the
        // household already Watched or a title that grounds another one.
        var seeds = SelectSeeds(snapshot, settings, now, ratingBarWaived);

        var cap = MemberCap.Clamp(maxItemsPerCategory);

        return seeds
            .Select(seed => PlanForSeed(seed.Seed, seed.QualifyingResults, cap, providerIds.GetValueOrDefault(seed.Seed.Id)))
            .ToList();
    }

    /// <summary>
    /// Builds one Recommendation Collection plan for a Seed: the collection name
    /// from the single formatter, the Seed's provider-id token, plus the Seed's
    /// similarity-ranked, capped member ids ordered from its scored Qualifying
    /// Results.
    /// </summary>
    private static RecommendationCollectionPlan PlanForSeed(
        ItemSnapshot seed,
        List<ScoredCandidate> qualifyingResults,
        int cap,
        ProviderId? providerId) =>
        new(
            seed.Id,
            seed.Name,
            CollectionSource.RecommendationCollectionName(seed.Name),
            RankMembers(qualifyingResults, cap).Select(item => item.Id).ToList(),
            providerId);

    /// <summary>
    /// Trailing provider-ID metadata suffixes Jellyfin appends to some item names,
    /// e.g. "{tvdb-466439}", "{tmdb-123}", "{imdb-tt0111161}". Matches only at the
    /// end of the name, so markers embedded mid-title are left alone.
    /// </summary>
    private static readonly Regex ProviderIdSuffix = new(
        @"\s*(?:\{\s*(?:tvdb|tmdb|imdb)\s*-[^}]*\})+\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// A single provider-ID metadata marker, e.g. "{tvdb-466439}": the recovery
    /// view of <see cref="ProviderIdSuffix"/>, used to extract the provider token
    /// from a raw name before the suffix strip pass.
    /// </summary>
    private static readonly Regex ProviderMarker = new(
        @"\{\s*(tvdb|tmdb|imdb)\s*-\s*([^{}]*)\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Extracts the Seed's typed provider-id from a raw item name's trailing
    /// provider-ID suffix; null when the name carries none. When markers are
    /// stacked, the first one wins. The marker's contents are normalized through
    /// <see cref="ProviderId.TryParse"/> — the provider is lower-cased and the
    /// id trimmed — so "{tvdb - 466439}" yields the same value as
    /// "{tvdb-466439}". A marker with an empty id yields null — there is no id
    /// to look up.
    /// </summary>
    private static ProviderId? ExtractProviderId(string name)
    {
        var suffix = ProviderIdSuffix.Match(name);
        if (!suffix.Success)
        {
            return null;
        }

        var marker = ProviderMarker.Match(suffix.Value);
        if (!marker.Success)
        {
            return null;
        }

        var id = marker.Groups[2].Value.Trim();
        return id.Length == 0 || !ProviderId.TryParse(marker.Groups[1].Value + "-" + id, out var providerId)
            ? null
            : providerId;
    }

    /// <summary>
    /// Returns a snapshot with trailing provider-ID metadata suffixes stripped from
    /// its name; the same instance when the name has no such suffix.
    /// </summary>
    private static ItemSnapshot CleanProviderIdSuffixes(ItemSnapshot item)
    {
        var name = ProviderIdSuffix.Replace(item.Name, string.Empty);
        return name == item.Name ? item : item with { Name = name };
    }

    /// <summary>
    /// Picks the Seeds: the <paramref name="settings"/>-capped number of best-ranked
    /// eligible items within the lookback window (inclusive at the window's edge).
    /// Ranking is by quality: a Seed's Qualifying Result count — the unwatched items
    /// its similarity would ground and that clear the rating bar (waived library-wide
    /// when <paramref name="ratingBarWaived"/>) — descending, with last-played recency,
    /// name (case-insensitive), and id as deterministic tie-breaks. Seeds are also
    /// deduplicated by name (case-insensitive), keeping the best-ranked version:
    /// the collection name is derived from the Seed's name, so two Seeds sharing a
    /// name would otherwise plan the same collection twice. A Seed that grounds no
    /// Qualifying Result is dropped — a Recommendation Collection must be grounded
    /// in its Seed, so an ungrounded Seed would plan an empty collection. Each
    /// selected Seed travels with its scored Qualifying Results — scored once
    /// here against the unwatched pool — so member ordering never re-scores
    /// the pool.
    /// </summary>
    private static List<(ItemSnapshot Seed, List<ScoredCandidate> QualifyingResults)> SelectSeeds(
        List<ItemSnapshot> items,
        RecommendationSettings settings,
        DateTime now,
        bool ratingBarWaived)
    {
        var seedCount = Math.Clamp(settings.SeedCount, 1, ConfigurationDefaults.MaxSeedCount);
        var lookbackStart = now.AddDays(-Math.Max(settings.LookbackDays, 1));

        // The pool is every unwatched item: Seeds are Watched, so no Seed ever
        // lands in it, and this is the same pool members are drawn from — each
        // candidate Seed's Qualifying Results are scored against it once, and
        // the scored list doubles as the member-ordering input.
        var candidatePool = items.Where(item => !item.Watched).ToList();

        return items
            .Where(item => item.Watched
                && item.LastPlayed is { } lastPlayed
                && lastPlayed >= lookbackStart
                && !string.IsNullOrWhiteSpace(item.Name))
            .Select(item => (Seed: item, QualifyingResults: QualifyingResults(item, candidatePool, ratingBarWaived)))
            .Where(scored => scored.QualifyingResults.Count > 0)
            .OrderByDescending(scored => scored.QualifyingResults.Count)
            .ThenByDescending(scored => scored.Seed.LastPlayed)
            .ThenBy(scored => scored.Seed.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(scored => scored.Seed.Id)
            .DistinctBy(scored => scored.Seed.Name, StringComparer.OrdinalIgnoreCase)
            .Take(seedCount)
            .ToList();
    }

    /// <summary>
    /// Returns a Seed's Qualifying Results as scored candidates: the unwatched
    /// candidates whose similarity against the Seed scores above zero and that
    /// clear the rating bar (waived library-wide when <paramref name="ratingBarWaived"/>).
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
    /// run. Unrated candidates never clear an active bar.
    /// </summary>
    private static bool MeetsTheRatingBar(ItemSnapshot candidate, bool ratingBarWaived) =>
        ratingBarWaived || candidate.CommunityRating >= MinimumCommunityRating;

    /// <summary>
    /// Orders a Seed's scored Qualifying Results into the Recommendation
    /// Collection's members, capped at <paramref name="cap"/>: score
    /// descending, then name (case-insensitive), then id. The scoring and the
    /// rating-bar filter happened once per Seed in <see cref="QualifyingResults"/>.
    /// </summary>
    private static List<ItemSnapshot> RankMembers(List<ScoredCandidate> qualifyingResults, int cap) =>
        qualifyingResults
            .OrderByDescending(scored => scored.Score)
            .ThenBy(scored => scored.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(scored => scored.Item.Id)
            .Select(scored => scored.Item)
            .Take(cap)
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
