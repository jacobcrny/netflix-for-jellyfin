using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Pure planner for Recommendation Collections ("Because You Watched {Title}").
/// Picks Seeds — the most recently Watched items inside a lookback window — scores
/// unwatched candidates by plugin-computed similarity (genre overlap plus shared
/// cast/crew persons), and produces one plan per Seed. Its signatures contain no
/// Jellyfin types.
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
/// Ordering is deterministic so repeated runs are stable: members are ranked by
/// score descending, then by name (case-insensitive), then by id; Seeds are picked
/// by last-played recency descending, then by name, then by id.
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
    /// Upper bound on the number of Seeds a single run plans for. Distinct from
    /// the shared member cap (<see cref="MemberCap"/>), which caps the members
    /// of each collection.
    /// </summary>
    private const int MaxSeedCount = 50;

    /// <summary>
    /// Plans the Recommendation Collections for a run.
    /// </summary>
    /// <param name="items">The candidate item snapshots (the whole library view the adapter gathered).</param>
    /// <param name="settings">The Recommendation Collections settings; a disabled setting yields an empty plan.</param>
    /// <param name="maxItemsPerCategory">The global per-collection cap, clamped by <see cref="MemberCap.Clamp"/> — the same shared cap <see cref="CategoryEngine.SelectMatches"/> applies.</param>
    /// <param name="now">Current time: the reference for the lookback window.</param>
    /// <returns>One plan per Seed, most recent Seed first, each with its collection name and ranked member ids.</returns>
    public static IReadOnlyList<RecommendationCollectionPlan> Plan(
        IEnumerable<ItemSnapshot> items,
        RecommendationSettings settings,
        int maxItemsPerCategory,
        DateTime now)
    {
        if (!settings.Enabled)
        {
            // Feature off: plan nothing. Existing Recommendation Collections are
            // left untouched — cleanup of aged-out Seeds is a separate concern.
            return [];
        }

        // Materialize once: every sweep below reads this list, never the lazy
        // input. One sweep picks the Seeds; one sweep derives the member pool;
        // each plan then ranks the pool against its Seed. Names are stripped of
        // trailing provider-ID metadata suffixes ("{tvdb-…}", "{tmdb-…}",
        // "{imdb-…}") in this input pass, so Seed dedup, collection names, and
        // member tie-breaks all see one clean name per title.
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

        var seeds = SelectSeeds(snapshot, settings, now);
        var seedIds = seeds.Select(seed => seed.Id).ToHashSet();

        // Members exclude Watched items and every Seed — not just the collection's
        // own Seed, so no Recommendation Collection ever recommends a title the
        // household already Watched or a title that grounds another one.
        var candidates = snapshot
            .Where(item => !item.Watched && !seedIds.Contains(item.Id))
            .ToList();

        var cap = MemberCap.Clamp(maxItemsPerCategory);

        return seeds
            .Select(seed => PlanForSeed(seed, candidates, cap, providerIds.GetValueOrDefault(seed.Id)))
            .ToList();
    }

    /// <summary>
    /// Builds one Recommendation Collection plan for a Seed: the collection name
    /// from the single formatter, the Seed's provider-id token, plus the Seed's
    /// similarity-ranked, capped member ids.
    /// </summary>
    private static RecommendationCollectionPlan PlanForSeed(ItemSnapshot seed, List<ItemSnapshot> candidates, int cap, ProviderId? providerId) =>
        new(
            seed.Id,
            seed.Name,
            CollectionSource.RecommendationCollectionName(seed.Name),
            RankMembers(seed, candidates, cap).Select(item => item.Id).ToList(),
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
    /// Picks the Seeds: the <paramref name="settings"/>-capped number of most
    /// recently Watched items whose last-played timestamp falls inside the
    /// lookback window (inclusive at the window's edge). Watched items without a
    /// known last-played timestamp cannot be recency-ranked, and items without a
    /// name cannot ground a collection name, so both are skipped. Seeds are also
    /// deduplicated by name (case-insensitive), keeping the most recent: the
    /// collection name is derived from the Seed's name, so two Seeds sharing a
    /// name would otherwise plan the same collection twice.
    /// </summary>
    private static List<ItemSnapshot> SelectSeeds(List<ItemSnapshot> items, RecommendationSettings settings, DateTime now)
    {
        var seedCount = Math.Clamp(settings.SeedCount, 1, MaxSeedCount);
        var lookbackStart = now.AddDays(-Math.Max(settings.LookbackDays, 1));

        return items
            .Where(item => item.Watched
                && item.LastPlayed is { } lastPlayed
                && lastPlayed >= lookbackStart
                && !string.IsNullOrWhiteSpace(item.Name))
            .OrderByDescending(item => item.LastPlayed)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Id)
            .DistinctBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Take(seedCount)
            .ToList();
    }

    /// <summary>
    /// Scores and ranks the candidates against one Seed, capped at
    /// <paramref name="cap"/>. Only candidates with a positive score make the Recommendation Collection.
    /// </summary>
    private static List<ItemSnapshot> RankMembers(ItemSnapshot seed, List<ItemSnapshot> candidates, int cap)
    {
        var seedGenres = new HashSet<string>(seed.Genres, StringComparer.OrdinalIgnoreCase);
        var seedPersons = new HashSet<string>(seed.Persons ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        return candidates
            .Select(candidate => (Item: candidate, Score: Score(seedGenres, seedPersons, candidate)))
            .Where(scored => scored.Score > 0)
            .OrderByDescending(scored => scored.Score)
            .ThenBy(scored => scored.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(scored => scored.Item.Id)
            .Select(scored => scored.Item)
            .Take(cap)
            .ToList();
    }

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
