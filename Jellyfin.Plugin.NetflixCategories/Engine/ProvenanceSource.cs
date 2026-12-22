namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The kind of source a managed artifact is derived from.
/// </summary>
public enum ProvenanceSourceKind
{
    /// <summary>The Managed Collection mirrors a configured Category.</summary>
    Category,

    /// <summary>The artifact is grounded in a Seed: a legacy household
    /// Recommendation Collection (no owning user), a user-owned Recommendation
    /// Collection (BoxSet), or — for playlist-era entries — a Recommendation
    /// Playlist.</summary>
    Seed,
}

/// <summary>
/// The artifact kind of a <see cref="ProvenanceSource">ProvenanceSource</see>,
/// derived in memory from its fields — the one place the four-way artifact-kind
/// taxonomy is stated, so no planner or adapter re-derives it ad hoc:
/// <list type="bullet">
/// <item><see cref="ManagedCollection"/> — a Managed Collection mirroring a
/// configured Category (a Category source);</item>
/// <item><see cref="LegacyHouseholdCollection"/> — the 1.x-era household
/// Recommendation Collection the registry still owns: a Seed source with no
/// owning user;</item>
/// <item><see cref="UserOwnedArtifact"/> — a Seed source with an owning user:
/// either a user-owned Recommendation Collection (registered under
/// <see cref="ProvenanceRegistry.Entries"/>) or a playlist-era Recommendation
/// Playlist (registered under <see cref="ProvenanceRegistry.Playlists"/>).
/// Which of the two the source is is decided by the map that holds it — the
/// fields alone cannot tell the two collection kinds apart, and the
/// registry file (ADR 0004: no schema changes) records no more.</item>
/// </list>
/// </summary>
public enum ProvenanceArtifactKind
{
    /// <summary>A Managed Collection mirroring a configured Category.</summary>
    ManagedCollection,

    /// <summary>A legacy household Recommendation Collection: Seed-sourced,
    /// no owning user.</summary>
    LegacyHouseholdCollection,

    /// <summary>A user-owned artifact: a user-owned Recommendation Collection
    /// or a playlist-era Recommendation Playlist — decided by the registry map
    /// holding the source, not by its fields.</summary>
    UserOwnedArtifact,
}

/// <summary>
/// The provenance of a plugin-owned artifact — a Managed Collection, a
/// Recommendation Collection (BoxSet), or a playlist-era Recommendation
/// Playlist: what it derives from, and for the user-scoped kinds, the user who
/// owns it. Recorded in the <see cref="ProvenanceRegistry"/>: collection
/// entries under the collection's id, playlist entries under their
/// (user, seed) key.
/// </summary>
/// <param name="Kind">Whether the artifact mirrors a Category or a Seed.</param>
/// <param name="Name">For a Category source, the Category's configured name; for a Seed source, the Seed's display name.</param>
/// <param name="SeedId">For a Seed source, the id of the Seed item; null for a Category source.</param>
/// <param name="UserId">The owning user's id: set for a user-owned Recommendation Collection entry and for a playlist-era Recommendation Playlist entry, null for a Category collection and a legacy household collection.</param>
/// <param name="PlaylistId">For a playlist-era Recommendation Playlist entry, the id of the Jellyfin playlist artifact the entry owns — the link the playlist-era migration uses to find the playlist to delete. Null for Managed Collections (whose id is the <see cref="ProvenanceRegistry.Entries"/> key) and for playlist entries written before the field existed or carrying an unparseable hint; a Managed Collection source never carries one.</param>
public sealed record ProvenanceSource(ProvenanceSourceKind Kind, string Name, Guid? SeedId = null, Guid? UserId = null, Guid? PlaylistId = null)
{
    /// <summary>
    /// The artifact kind of this source — the in-memory discriminator for the
    /// four-way taxonomy (see <see cref="ProvenanceArtifactKind"/>): a
    /// Category source is a Managed Collection, a user-less Seed source is a
    /// legacy household Recommendation Collection, and a Seed source with an
    /// owning user is a user-owned artifact. In-memory only: the registry file
    /// keeps no artifact-kind field (ADR 0004: no schema changes).
    /// </summary>
    public ProvenanceArtifactKind ArtifactKind =>
        Kind == ProvenanceSourceKind.Category
            ? ProvenanceArtifactKind.ManagedCollection
            : UserId.HasValue
                ? ProvenanceArtifactKind.UserOwnedArtifact
                : ProvenanceArtifactKind.LegacyHouseholdCollection;

    /// <summary>
    /// Whether this source is a user-owned artifact — a Seed source with an
    /// owning user, so either a user-owned Recommendation Collection entry or
    /// a playlist-era Recommendation Playlist entry. Consulted by
    /// <see cref="ProvenanceRegistry.WithPlaylist"/>'s ownership guard, which
    /// requires a Seed source carrying the key's ids; it never tells the two
    /// collection kinds apart — the registry map holding the entry does.
    /// </summary>
    public bool IsUserOwnedArtifact => ArtifactKind == ProvenanceArtifactKind.UserOwnedArtifact;

    /// <summary>
    /// The canonical collection name for this source: the Category name verbatim,
    /// or "Because You Watched {Seed name}" for a Seed, formatted by
    /// <see cref="RecommendationCollectionName"/>. The registry records the
    /// owning user's id, not their display name, so a Seed source always takes
    /// the formatter's unprefixed fallback.
    /// </summary>
    public string CollectionName => Kind == ProvenanceSourceKind.Seed ? RecommendationCollectionName(null, Name) : Name;

    /// <summary>
    /// The single formatter for Recommendation Collection names: "{User} —
    /// Because You Watched {Seed title}", the username joined by an em dash
    /// (U+2014). <see cref="RecommendationPlanner"/> calls it when it plans a
    /// Recommendation Collection; <see cref="CollectionName"/> calls it when
    /// reproducing the name from a Seed source.
    /// <para>
    /// When the display name is null, empty, or whitespace-only the username
    /// prefix is omitted and the name falls back to "Because You Watched
    /// {Seed title}" — an attribution prefix without a name would be dangling,
    /// and the plan still needs the Seed's title. This is also what
    /// <see cref="CollectionName"/> produces for a Seed source: the registry
    /// records the owning user's id, not their display name, so a name
    /// reproduced from a registry entry always takes the unprefixed fallback.
    /// </para>
    /// </summary>
    /// <param name="username">The user's display name, or null/whitespace when unknown — the prefix is then omitted.</param>
    /// <param name="seedTitle">The Seed's display name.</param>
    public static string RecommendationCollectionName(string? username, string seedTitle) =>
        string.IsNullOrWhiteSpace(username)
            ? $"Because You Watched {seedTitle}"
            : $"{username.Trim()} \u2014 Because You Watched {seedTitle}";
}
