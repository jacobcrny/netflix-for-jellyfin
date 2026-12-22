namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The (user, seed) key of a playlist-era Recommendation Playlist entry in
/// the provenance registry: one playlist per user per Seed, so the same title
/// seeds separate playlists for different users.
/// </summary>
/// <param name="UserId">The id of the user who owns the playlist.</param>
/// <param name="SeedId">The id of the Seed item grounding the playlist.</param>
public readonly record struct PlaylistKey(Guid UserId, Guid SeedId);

/// <summary>
/// The provenance registry: the plugin's only ownership mechanism. Maps each
/// plugin-owned artifact — a Managed Collection or a playlist-era
/// Recommendation Playlist — to the <see cref="ProvenanceSource"/> it is
/// derived from: Managed Collections under the collection's id
/// (<see cref="Entries"/>), playlist-era Recommendation Playlists under their
/// (user, seed) key (<see cref="Playlists"/>). Persisted
/// as a small JSON state file (see <see cref="ProvenanceRegistryFile"/>);
/// a missing or corrupt file loads as <see cref="Empty"/>, which the
/// <see cref="ManagedCollectionPlanner"/> treats as the first 2.0 run.
/// </summary>
public sealed record ProvenanceRegistry
{
    /// <summary>
    /// An empty registry: no artifacts are owned. Equivalent to a missing or
    /// corrupt state file — the first-run migration window.
    /// </summary>
    public static readonly ProvenanceRegistry Empty = new(
        new Dictionary<Guid, ProvenanceSource>(),
        new Dictionary<PlaylistKey, ProvenanceSource>());

    /// <summary>
    /// Initializes the registry with the given collection entries and,
    /// optionally, Recommendation Playlist entries.
    /// </summary>
    /// <param name="entries">The registered Managed Collections, keyed by collection id.</param>
    /// <param name="playlists">The registered Recommendation Playlists, keyed by (user, seed); null or omitted for none.</param>
    public ProvenanceRegistry(
        IReadOnlyDictionary<Guid, ProvenanceSource> entries,
        IReadOnlyDictionary<PlaylistKey, ProvenanceSource>? playlists = null)
    {
        Entries = entries;
        Playlists = playlists ?? new Dictionary<PlaylistKey, ProvenanceSource>();
    }

    /// <summary>
    /// Gets the registered Managed Collections, keyed by collection id.
    /// </summary>
    public IReadOnlyDictionary<Guid, ProvenanceSource> Entries { get; }

    /// <summary>
    /// Gets the registered playlist-era Recommendation Playlists, keyed by
    /// (user, seed) — the playlist → Recommendation Collections migration's
    /// targets; empty once the migration has run.
    /// </summary>
    public IReadOnlyDictionary<PlaylistKey, ProvenanceSource> Playlists { get; }

    /// <summary>
    /// Gets a value indicating whether the registry owns no artifacts. An empty
    /// registry opens the first-run migration window.
    /// </summary>
    public bool IsEmpty => Entries.Count == 0 && Playlists.Count == 0;

    /// <summary>
    /// Returns a new registry with the collection registered (or re-registered)
    /// under the given source. The original registry is not modified.
    /// </summary>
    /// <param name="collectionId">The collection's identifier.</param>
    /// <param name="source">The source to record.</param>
    /// <returns>A new registry containing the updated entry.</returns>
    public ProvenanceRegistry With(Guid collectionId, ProvenanceSource source)
    {
        var entries = new Dictionary<Guid, ProvenanceSource>(Entries) { [collectionId] = source };
        return new ProvenanceRegistry(entries, Playlists);
    }

    /// <summary>
    /// Returns a new registry without the collection's entry. The original
    /// registry is not modified.
    /// </summary>
    /// <param name="collectionId">The collection's identifier.</param>
    /// <returns>A new registry without the entry, or this registry when the collection was not registered.</returns>
    public ProvenanceRegistry Without(Guid collectionId)
    {
        if (!Entries.ContainsKey(collectionId))
        {
            return this;
        }

        var entries = new Dictionary<Guid, ProvenanceSource>(Entries);
        entries.Remove(collectionId);
        return new ProvenanceRegistry(entries, Playlists);
    }

    /// <summary>
    /// Returns a new registry with the Recommendation Playlist registered (or
    /// re-registered) under the given (user, seed) key. The source must carry
    /// the key's user id and Seed id: the state file persists the source's own
    /// id fields and a load rebuilds the key from them, so a mismatched source
    /// would be silently re-keyed on the next load — the guard fails fast here.
    /// The original registry is not modified.
    /// </summary>
    /// <param name="key">The playlist's (user, seed) key.</param>
    /// <param name="source">The source to record: a Seed source whose user and Seed ids match the key.</param>
    /// <returns>A new registry containing the updated entry.</returns>
    public ProvenanceRegistry WithPlaylist(PlaylistKey key, ProvenanceSource source)
    {
        if (!source.IsPlaylist || source.UserId != key.UserId || source.SeedId != key.SeedId)
        {
            throw new ArgumentException(
                $"Playlist key ({key.UserId}, {key.SeedId}) requires a Seed source carrying that key's user and Seed ids: the state file persists the source's own id fields and a load rebuilds the key from them, so a mismatched source would be silently re-keyed on the next load.");
        }

        var playlists = new Dictionary<PlaylistKey, ProvenanceSource>(Playlists) { [key] = source };
        return new ProvenanceRegistry(Entries, playlists);
    }

    /// <summary>
    /// Returns a new registry without the playlist's entry. The original
    /// registry is not modified.
    /// </summary>
    /// <param name="key">The playlist's (user, seed) key.</param>
    /// <returns>A new registry without the entry, or this registry when the playlist was not registered.</returns>
    public ProvenanceRegistry WithoutPlaylist(PlaylistKey key)
    {
        if (!Playlists.ContainsKey(key))
        {
            return this;
        }

        var playlists = new Dictionary<PlaylistKey, ProvenanceSource>(Playlists);
        playlists.Remove(key);
        return new ProvenanceRegistry(Entries, playlists);
    }
}
