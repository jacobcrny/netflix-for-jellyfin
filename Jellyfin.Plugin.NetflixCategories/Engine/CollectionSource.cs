namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The kind of source a managed collection is derived from.
/// </summary>
public enum CollectionSourceKind
{
    /// <summary>The collection mirrors a configured Category.</summary>
    Category,

    /// <summary>The collection is a Recommendation Collection grounded in a Seed.</summary>
    Seed,
}

/// <summary>
/// The provenance of a managed collection: what it is derived from. Recorded in
/// the <see cref="ProvenanceRegistry"/> under the collection's id.
/// </summary>
/// <param name="Kind">Whether the collection mirrors a Category or a Seed.</param>
/// <param name="Name">For a Category source, the Category's configured name; for a Seed source, the Seed's display name.</param>
/// <param name="SeedId">For a Seed source, the id of the Seed item; null for a Category source.</param>
public sealed record CollectionSource(CollectionSourceKind Kind, string Name, Guid? SeedId = null)
{
    /// <summary>
    /// The canonical collection name for this source: the Category name verbatim,
    /// or "Because You Watched {Seed name}" for a Seed, formatted by
    /// <see cref="RecommendationCollectionName"/>.
    /// </summary>
    public string CollectionName => Kind == CollectionSourceKind.Seed ? RecommendationCollectionName(Name) : Name;

    /// <summary>
    /// The single formatter for Recommendation Collection names: "Because You
    /// Watched {Seed title}". <see cref="RecommendationPlanner"/> calls it when
    /// it plans a collection; <see cref="CollectionName"/> calls it when
    /// reproducing the name from a Seed source.
    /// </summary>
    public static string RecommendationCollectionName(string seedTitle) => $"Because You Watched {seedTitle}";
}
