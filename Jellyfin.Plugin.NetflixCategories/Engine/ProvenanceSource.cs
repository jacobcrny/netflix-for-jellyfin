namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The kind of source a managed artifact is derived from.
/// </summary>
public enum ProvenanceSourceKind
{
    /// <summary>The Managed Collection mirrors a configured Category.</summary>
    Category,

    /// <summary>The artifact is grounded in a Seed: a legacy Recommendation
    /// Collection, or — when the owning user's id is present — a Recommendation
    /// Playlist.</summary>
    Seed,
}

/// <summary>
/// The provenance of a plugin-owned artifact — a Managed Collection or a
/// Recommendation Playlist: what it derives from, and for a playlist, the user
/// who owns it. Recorded in the <see cref="ProvenanceRegistry"/>: collection
/// entries under the collection's id, playlist entries under their
/// (user, seed) key.
/// </summary>
/// <param name="Kind">Whether the artifact mirrors a Category or a Seed.</param>
/// <param name="Name">For a Category source, the Category's configured name; for a Seed source, the Seed's display name.</param>
/// <param name="SeedId">For a Seed source, the id of the Seed item; null for a Category source.</param>
/// <param name="ProviderId">For a Seed source, the typed provider-id extracted from the Seed's raw name (see <see cref="ProviderId"/>), used to resolve an external poster when the Seed's local poster is unavailable; null for a Category source or when the Seed's name carried no provider-ID marker. Recommendation Playlist sources never carry one — playlists have no poster chain.</param>
/// <param name="UserId">The owning user's id; set exactly for a Recommendation Playlist entry, null for a Managed Collection.</param>
/// <param name="PlaylistId">For a Recommendation Playlist entry, the id of the Jellyfin playlist artifact the entry owns — the link reconciliation uses to match ownership against the playlists that exist. Null for Managed Collections (whose id is the <see cref="ProvenanceRegistry.Entries"/> key) and for playlist entries written before the field existed or carrying an unparseable hint; a Managed Collection source never carries one.</param>
public sealed record ProvenanceSource(ProvenanceSourceKind Kind, string Name, Guid? SeedId = null, ProviderId? ProviderId = null, Guid? UserId = null, Guid? PlaylistId = null)
{
    /// <summary>
    /// Whether this source identifies a Recommendation Playlist — a Seed source
    /// with an owning user — rather than a Managed Collection.
    /// </summary>
    public bool IsPlaylist => Kind == ProvenanceSourceKind.Seed && UserId.HasValue;
    /// <summary>
    /// The canonical collection name for this source: the Category name verbatim,
    /// or "Because You Watched {Seed name}" for a Seed, formatted by
    /// <see cref="RecommendationCollectionName"/>.
    /// </summary>
    public string CollectionName => Kind == ProvenanceSourceKind.Seed ? RecommendationCollectionName(Name) : Name;

    /// <summary>
    /// The single formatter for Recommendation Collection names: "Because You
    /// Watched {Seed title}". <see cref="RecommendationPlanner"/> calls it when
    /// it plans a collection; <see cref="CollectionName"/> calls it when
    /// reproducing the name from a Seed source.
    /// </summary>
    public static string RecommendationCollectionName(string seedTitle) => $"Because You Watched {seedTitle}";
}
