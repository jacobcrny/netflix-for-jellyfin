using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The shared Nameless Item rule: one definition of a "no usable name"
/// item, used by the snapshot adapter's ingestion guard and the
/// recommendation planner's input path, so the two layers can never
/// drift apart on what counts as nameless. Per the project glossary, a
/// Nameless Item — null, whitespace-only, or empty after its trailing
/// provider-ID suffixes are stripped — cannot be a Match, a Seed, or a
/// Qualifying Result: it is invisible to every curated artifact.
/// </summary>
/// <remarks>
/// Internal by design: the planner's public Plan entry is the one test
/// seam and already pins the skip contract this helper enforces; the
/// adapter has no test surface (ADR 0001), so neither layer gains a
/// test surface through this file.
/// </remarks>
internal static class ItemNameFilter
{
    /// <summary>
    /// Trailing provider-ID metadata suffixes Jellyfin appends to some item names,
    /// e.g. "{tvdb-466439}", "{tmdb-123}", "{imdb-tt0111161}". Matches only at the
    /// end of the name, so markers embedded mid-title are left alone.
    /// </summary>
    private static readonly Regex ProviderIdSuffix = new(
        @"\s*(?:\{\s*(?:tvdb|tmdb|imdb)\s*-[^}]*\})+\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Strips trailing provider-ID metadata suffixes from a name; returns
    /// the name unchanged when it carries no such suffix. A null or
    /// whitespace-only name is returned untouched: the regex never
    /// receives a null.
    /// </summary>
    internal static string? CleanProviderIdSuffixes(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        return ProviderIdSuffix.Replace(name, string.Empty);
    }

    /// <summary>
    /// Whether a name has no usable value — a Nameless Item in the
    /// glossary's sense: null, whitespace-only, or empty after trailing
    /// provider-ID suffixes are stripped. A predicate only: an item
    /// that is not nameless may still carry a suffix and keeps its name
    /// unchanged.
    /// </summary>
    internal static bool IsNameless(string? name) => string.IsNullOrWhiteSpace(CleanProviderIdSuffixes(name));
}
