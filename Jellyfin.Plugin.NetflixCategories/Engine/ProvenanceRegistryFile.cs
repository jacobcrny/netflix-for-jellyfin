using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// Persistence for the <see cref="ProvenanceRegistry"/>: a small JSON state file
/// mapping Managed Collections to their sources and Recommendation Playlists to
/// theirs. Loading is tolerant — a missing, unreadable, or corrupt file loads as
/// <see cref="ProvenanceRegistry.Empty"/>, which opens the first-run migration
/// window; the migration rules are idempotent, so a lost registry re-migrates
/// safely. Saving is atomic — the file is written to a temp path next to the
/// target and then moved over it, so a crash mid-write can never leave a
/// half-written registry behind.
/// </summary>
public static class ProvenanceRegistryFile
{
    /// <summary>
    /// The registry file's name, stored in the plugin's data directory.
    /// </summary>
    public const string FileName = "provenance-registry.json";

    /// <summary>
    /// The registry schema version this build writes and understands.
    /// </summary>
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Loads the registry from a JSON state file. A missing, unreadable, corrupt,
    /// or future-versioned file yields an empty registry (first-run behaviour);
    /// individual malformed entries — unparseable ids, unknown sources, missing
    /// names, Seed sources without a SeedId, or an unparseable owning user's id
    /// — are skipped rather than failing the whole load. Playlist entries missing
    /// the owning user's id, the Seed's
    /// id, or the name are skipped the same way. Members no longer mapped by this
    /// build — files written before the provider-id field was removed still
    /// carry it — are ignored: the entry's ownership survives. A playlist entry
    /// whose artifact-id hint is missing — a file written before the field
    /// existed — or unparseable loads as null the same way: the entry's (user,
    /// seed) ownership survives a corrupt artifact hint.
    /// </summary>
    /// <param name="path">Full path of the registry file.</param>
    /// <returns>The loaded registry, or <see cref="ProvenanceRegistry.Empty"/> when there is nothing usable to load.</returns>
    public static ProvenanceRegistry Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return ProvenanceRegistry.Empty;
            }

            var file = JsonSerializer.Deserialize<RegistryFile>(File.ReadAllText(path), SerializerOptions);
            if (file is null || file.Version > CurrentVersion || (file.Collections is null && file.Playlists is null))
            {
                return ProvenanceRegistry.Empty;
            }

            var entries = new Dictionary<Guid, ProvenanceSource>();
            if (file.Collections is not null)
            {
                foreach (var (key, entry) in file.Collections)
                {
                    if (!Guid.TryParse(key, out var collectionId)
                        || entry is null
                        || !Enum.TryParse(entry.Source, ignoreCase: true, out ProvenanceSourceKind kind)
                        || string.IsNullOrWhiteSpace(entry.Name)
                        || (kind == ProvenanceSourceKind.Seed && entry.SeedId is null))
                    {
                        continue;
                    }

                    // The owning user's id is an additive optional field: an
                    // entry missing it — a file written before the field
                    // existed — loads with a null user, the legacy household
                    // semantics. An entry carrying an unparseable value is
                    // skipped rather than loaded as user-less: a null user
                    // would present a live, user-owned Recommendation
                    // Collection as a legacy household artifact the migration
                    // deletes, so skipping is the non-destructive read.
                    Guid? userId = null;
                    if (entry.UserId is { } userIdWire)
                    {
                        if (!Guid.TryParse(userIdWire, out var parsedUserId))
                        {
                            continue;
                        }

                        userId = parsedUserId;
                    }

                    entries[collectionId] = new ProvenanceSource(kind, entry.Name, entry.SeedId, userId);
                }
            }

            var playlists = new Dictionary<PlaylistKey, ProvenanceSource>();
            if (file.Playlists is not null)
            {
                foreach (var entry in file.Playlists.Values)
                {
                    // The entry's own id fields are authoritative; the map key
                    // is a write-side composite. A playlist entry without a
                    // parseable user id, Seed id, or name is skipped — the
                    // rest of the file still loads. The artifact-id hint is
                    // not an identity field: one that is missing or
                    // unparseable loads as null, so the entry's ownership
                    // survives.
                    if (entry is null
                        || string.IsNullOrWhiteSpace(entry.Name)
                        || entry.UserId is not { } userIdWire || !Guid.TryParse(userIdWire, out var userId)
                        || entry.SeedId is not { } seedIdWire || !Guid.TryParse(seedIdWire, out var seedId))
                    {
                        continue;
                    }

                    var playlistId = entry.PlaylistId is { } playlistIdWire && Guid.TryParse(playlistIdWire, out var parsedPlaylistId)
                        ? parsedPlaylistId
                        : (Guid?)null;

                    playlists[new PlaylistKey(userId, seedId)] = new ProvenanceSource(ProvenanceSourceKind.Seed, entry.Name, seedId, userId, playlistId);
                }
            }

            return new ProvenanceRegistry(entries, playlists);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return ProvenanceRegistry.Empty;
        }
    }

    /// <summary>
    /// Saves the registry to a JSON state file atomically: the content is written
    /// to a temporary file next to the target, then moved over the target, so
    /// readers never observe a partially written registry.
    /// </summary>
    /// <param name="path">Full path of the registry file.</param>
    /// <param name="registry">The registry to persist.</param>
    public static void Save(string path, ProvenanceRegistry registry)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var file = new RegistryFile
        {
            Version = CurrentVersion,
            Collections = registry.Entries.ToDictionary(
                entry => entry.Key.ToString(),
                entry => new RegistryFileEntry
                {
                    Source = entry.Value.Kind.ToString(),
                    Name = entry.Value.Name,
                    SeedId = entry.Value.SeedId,
                    UserId = entry.Value.UserId?.ToString(),
                }),
            Playlists = registry.Playlists.ToDictionary(
                entry => $"{entry.Key.UserId}:{entry.Key.SeedId}",
                entry => new PlaylistFileEntry
                {
                    UserId = entry.Value.UserId?.ToString(),
                    SeedId = entry.Value.SeedId?.ToString(),
                    Name = entry.Value.Name,
                    PlaylistId = entry.Value.PlaylistId?.ToString(),
                }),
        };

        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(file, SerializerOptions));
        File.Move(tempPath, path, overwrite: true);
    }

    private sealed class RegistryFile
    {
        public int Version { get; set; }

        public Dictionary<string, RegistryFileEntry>? Collections { get; set; }

        /// <summary>
        /// Recommendation Playlist entries, keyed on the write-side composite
        /// "{userId}:{seedId}". Absent from registry files written before
        /// playlist entries existed — those load as no playlists.
        /// </summary>
        public Dictionary<string, PlaylistFileEntry>? Playlists { get; set; }
    }

    private sealed class RegistryFileEntry
    {
        public string Source { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public Guid? SeedId { get; set; }

        /// <summary>
        /// The owning user's id for a user-owned Recommendation Collection
        /// entry. Additive optional field: an entry missing it — a file
        /// written before the field existed — loads with a null user (the
        /// legacy household semantics); an entry carrying an unparseable value
        /// is skipped on load rather than read as user-less, so a corrupt
        /// hint can never turn a live, user-owned Recommendation Collection
        /// into a legacy household migration target.
        /// </summary>
        public string? UserId { get; set; }
    }

    private sealed class PlaylistFileEntry
    {
        /// <summary>
        /// The owning user's id. Read leniently: an entry missing this, the
        /// Seed's id, or the name is skipped on load rather than failing the
        /// whole file.
        /// </summary>
        public string? UserId { get; set; }

        /// <summary>
        /// The id of the Seed item grounding the playlist (see
        /// <see cref="PlaylistFileEntry.UserId"/> for the lenient read).
        /// </summary>
        public string? SeedId { get; set; }

        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// The id of the Jellyfin playlist artifact the entry owns. Read
        /// leniently: an entry missing the field — files written before it
        /// existed — loads with a null artifact id, and one carrying an
        /// unparseable hint degrades to null the same way: the entry's
        /// (user, seed) ownership survives.
        /// </summary>
        public string? PlaylistId { get; set; }
    }
}
