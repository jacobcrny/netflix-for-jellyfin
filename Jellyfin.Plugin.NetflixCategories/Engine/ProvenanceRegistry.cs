namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The provenance registry: the plugin's only ownership mechanism. Maps each
/// managed collection's id to the <see cref="CollectionSource"/> it is derived
/// from. Persisted as a small JSON state file (see <see cref="ProvenanceRegistryFile"/>);
/// a missing or corrupt file loads as <see cref="Empty"/>, which the
/// <see cref="ManagedCollectionPlanner"/> treats as the first 2.0 run.
/// </summary>
public sealed record ProvenanceRegistry
{
    /// <summary>
    /// An empty registry: no collections are owned. Equivalent to a missing or
    /// corrupt state file — the first-run migration window.
    /// </summary>
    public static readonly ProvenanceRegistry Empty = new(new Dictionary<Guid, CollectionSource>());

    /// <summary>
    /// Initializes the registry with the given collection-id-to-source entries.
    /// </summary>
    /// <param name="entries">The registered collections, keyed by collection id.</param>
    public ProvenanceRegistry(IReadOnlyDictionary<Guid, CollectionSource> entries)
    {
        Entries = entries;
    }

    /// <summary>
    /// Gets the registered collections, keyed by collection id.
    /// </summary>
    public IReadOnlyDictionary<Guid, CollectionSource> Entries { get; }

    /// <summary>
    /// Gets a value indicating whether the registry owns no collections. An empty
    /// registry opens the first-run migration window.
    /// </summary>
    public bool IsEmpty => Entries.Count == 0;

    /// <summary>
    /// Looks up the source registered for a collection.
    /// </summary>
    /// <param name="collectionId">The collection's identifier.</param>
    /// <param name="source">The registered source, when the collection is registered.</param>
    /// <returns><see langword="true"/> when the collection is registered; otherwise <see langword="false"/>.</returns>
    public bool TryGet(Guid collectionId, out CollectionSource source)
    {
        return Entries.TryGetValue(collectionId, out source!);
    }

    /// <summary>
    /// Returns a new registry with the collection registered (or re-registered)
    /// under the given source. The original registry is not modified.
    /// </summary>
    /// <param name="collectionId">The collection's identifier.</param>
    /// <param name="source">The source to record.</param>
    /// <returns>A new registry containing the updated entry.</returns>
    public ProvenanceRegistry With(Guid collectionId, CollectionSource source)
    {
        var entries = new Dictionary<Guid, CollectionSource>(Entries) { [collectionId] = source };
        return new ProvenanceRegistry(entries);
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

        var entries = new Dictionary<Guid, CollectionSource>(Entries);
        entries.Remove(collectionId);
        return new ProvenanceRegistry(entries);
    }
}
