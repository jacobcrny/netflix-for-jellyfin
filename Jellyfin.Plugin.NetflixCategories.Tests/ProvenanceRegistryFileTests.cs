using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the provenance registry state file: save/load
/// round-trips, tolerant loads (missing, corrupt, future-versioned, malformed
/// entries), and atomic overwrite. File-system behaviour only — no Jellyfin
/// types or mocks are involved.
/// </summary>
public class ProvenanceRegistryFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "netflix-categories-registry-tests", Guid.NewGuid().ToString("N"));

    private string FilePath(string name = ProvenanceRegistryFile.FileName) => Path.Combine(_directory, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temp directory.
        }
    }

    private static ProvenanceRegistry SampleRegistry()
    {
        var categoryCollectionId = Guid.NewGuid();
        var seedCollectionId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        return ProvenanceRegistry.Empty
            .With(categoryCollectionId, new ProvenanceSource(ProvenanceSourceKind.Category, "Horror"))
            .With(seedCollectionId, new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId));
    }

    [Fact]
    public void SaveThenLoad_RoundTripsCategoryAndSeedEntries()
    {
        var registry = SampleRegistry();
        ProvenanceRegistryFile.Save(FilePath(), registry);

        var loaded = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(registry.Entries.Count, loaded.Entries.Count);
        foreach (var (collectionId, source) in registry.Entries)
        {
            Assert.Equal(source, loaded.Entries[collectionId]);
        }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsAUserOwnedSeedCollectionEntry()
    {
        // A Recommendation Collection (BoxSet) entry is registered under the
        // BoxSet's id and carries the owning user's id — the household-visible
        // artifact's registry entry (ticket #49). The user id must survive the
        // round-trip: without it a user-owned entry would reload as a legacy
        // household entry and the next run's migration would delete it.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var collectionId = Guid.NewGuid();
        var registry = SampleRegistry()
            .With(collectionId, new ProvenanceSource(ProvenanceSourceKind.Seed, "Alice — Because You Watched Severance", seedId, userId));

        ProvenanceRegistryFile.Save(FilePath(), registry);

        var loaded = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(registry.Entries.Count, loaded.Entries.Count);
        Assert.Equal(
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Alice — Because You Watched Severance", seedId, userId),
            loaded.Entries[collectionId]);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsPlaylistEntriesWithUserIds()
    {
        // Recommendation Playlist entries are keyed on (user, seed) and carry
        // the owning user's id; they round-trip beside the collection entries
        // without disturbing them.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var registry = SampleRegistry()
            .WithPlaylist(new UserSeedKey(userId, seedId), new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId));

        ProvenanceRegistryFile.Save(FilePath(), registry);

        var loaded = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(registry.Entries.Count, loaded.Entries.Count);
        Assert.Equal(registry.Playlists.Count, loaded.Playlists.Count);
        Assert.Equal(
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId),
            loaded.Playlists[new UserSeedKey(userId, seedId)]);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsThePlaylistEntrysArtifactId()
    {
        // A playlist entry carries the id of the Jellyfin playlist artifact it
        // owns, so reconciliation can match registry ownership against the
        // playlists that exist; it round-trips with the entry.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty.WithPlaylist(
            new UserSeedKey(userId, seedId),
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId, playlistId));

        ProvenanceRegistryFile.Save(FilePath(), registry);

        var loaded = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId, playlistId),
            loaded.Playlists[new UserSeedKey(userId, seedId)]);
    }

    [Fact]
    public void Load_OldPlaylistEntryWithoutAnArtifactIdLoadsTheEntryWithNullArtifactId()
    {
        // Backward compatibility: playlist entries written before the
        // artifact-id field existed load unchanged — the field simply reads as
        // null, and the entry stays valid.
        Directory.CreateDirectory(_directory);
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "playlists": {
                "{{userId}}:{{seedId}}": { "userId": "{{userId}}", "seedId": "{{seedId}}", "name": "Severance" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId),
            registry.Playlists[new UserSeedKey(userId, seedId)]);
        Assert.Null(registry.Playlists[new UserSeedKey(userId, seedId)].PlaylistId);
    }

    [Fact]
    public void Load_UnparseableArtifactIdLoadsTheEntryWithNullArtifactId()
    {
        // An artifact-id hint that no longer parses degrades to null: the
        // entry's (user, seed) ownership survives.
        Directory.CreateDirectory(_directory);
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "playlists": {
                "{{userId}}:{{seedId}}": { "userId": "{{userId}}", "seedId": "{{seedId}}", "name": "Severance", "playlistId": "not-a-guid" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId),
            registry.Playlists[new UserSeedKey(userId, seedId)]);
        Assert.Null(registry.Playlists[new UserSeedKey(userId, seedId)].PlaylistId);
    }

    [Fact]
    public void Load_MissingFile_YieldsAnEmptyRegistry()
    {
        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.True(registry.IsEmpty);
    }

    [Fact]
    public void Load_CorruptFile_YieldsAnEmptyRegistry()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath(), "{ this is not valid json <<<");

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.True(registry.IsEmpty);
    }

    [Fact]
    public void Load_FutureVersionedFile_YieldsAnEmptyRegistry()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath(), """{"version": 999, "collections": {}}""");

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.True(registry.IsEmpty);
    }

    [Fact]
    public void Load_LegacyFileCarryingAProviderIdStillLoadsTheEntry()
    {
        // Backward compatibility: registry files written before the provider-id
        // field was removed still carry it. The field no longer maps to the
        // registry, and the loader ignores the unmapped member — the entry's
        // ownership survives.
        Directory.CreateDirectory(_directory);
        var collectionId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "collections": {
                "{{collectionId}}": { "source": "Seed", "name": "Severance", "seedId": "{{seedId}}", "providerId": "tvdb-466439" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId), registry.Entries[collectionId]);
    }

    [Fact]
    public void Load_LegacyCollectionEntryWithoutAUserIdLoadsTheEntryWithNullUserId()
    {
        // Backward compatibility: collection entries written before the userId
        // field existed load unchanged — the field simply reads as null (the
        // entry's legacy household semantics), and the entry stays valid.
        Directory.CreateDirectory(_directory);
        var collectionId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "collections": {
                "{{collectionId}}": { "source": "Seed", "name": "Because You Watched Severance", "seedId": "{{seedId}}" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Because You Watched Severance", seedId),
            registry.Entries[collectionId]);
        Assert.Null(registry.Entries[collectionId].UserId);
    }

    [Fact]
    public void Load_SkipsCollectionEntriesWithAnUnparseableUserId()
    {
        // A collection entry carrying a userId that no longer parses is skipped
        // rather than loaded with a null user: a null user would present the
        // entry as legacy household-owned, and the migration would delete a
        // live, user-owned Recommendation Collection. The rest of the file
        // still loads — skipping is the non-destructive read.
        Directory.CreateDirectory(_directory);
        var collectionId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "collections": {
                "{{collectionId}}": { "source": "Seed", "name": "Alice — Because You Watched Severance", "seedId": "{{seedId}}", "userId": "not-a-guid" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.True(registry.IsEmpty);
    }

    [Fact]
    public void Load_SkipsMalformedEntriesAndKeepsTheValidOnes()
    {
        Directory.CreateDirectory(_directory);
        var validId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "collections": {
                "not-a-guid": { "source": "Category", "name": "Horror" },
                "{{Guid.NewGuid()}}": { "source": "Bogus", "name": "Horror" },
                "{{Guid.NewGuid()}}": { "source": "Seed", "name": "Severance" },
                "{{Guid.NewGuid()}}": { "source": "Category", "name": "" },
                "{{validId}}": { "source": "Category", "name": "Horror" },
                "{{Guid.NewGuid()}}": { "source": "Seed", "name": "Silo", "seedId": "{{seedId}}" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(2, registry.Entries.Count);
        Assert.Equal(new ProvenanceSource(ProvenanceSourceKind.Category, "Horror"), registry.Entries[validId]);
        Assert.Contains(registry.Entries.Values, source => source.Kind == ProvenanceSourceKind.Seed && source.SeedId == seedId);
    }

    [Fact]
    public void Load_SkipsPlaylistEntriesMissingUserIdOrSeedId()
    {
        // Playlist entries missing the owning user's id, the Seed's id, or the
        // name are skipped on load — the rest of the file, collection entries
        // included, still loads.
        Directory.CreateDirectory(_directory);
        var collectionId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "collections": {
                "{{collectionId}}": { "source": "Category", "name": "Horror" }
              },
              "playlists": {
                "no-user": { "seedId": "{{seedId}}", "name": "Severance" },
                "no-seed": { "userId": "{{userId}}", "name": "Severance" },
                "garbage-user": { "userId": "not-a-guid", "seedId": "{{seedId}}", "name": "Silo" },
                "no-name": { "userId": "{{userId}}", "seedId": "{{seedId}}", "name": "", "playlistId": "{{Guid.NewGuid()}}" },
                "{{userId}}:{{seedId}}": { "userId": "{{userId}}", "seedId": "{{seedId}}", "name": "Severance" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(1, registry.Playlists.Count);
        Assert.Equal(
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId),
            registry.Playlists[new UserSeedKey(userId, seedId)]);
        Assert.Equal(new ProvenanceSource(ProvenanceSourceKind.Category, "Horror"), registry.Entries[collectionId]);
    }

    [Fact]
    public void Load_PlaylistOnlyFileWithoutCollectionsLoadsThePlaylists()
    {
        // The playlists property is additive: a file carrying only playlists
        // (no collections property at all) loads them rather than yielding
        // the empty registry.
        Directory.CreateDirectory(_directory);
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "playlists": {
                "{{userId}}:{{seedId}}": { "userId": "{{userId}}", "seedId": "{{seedId}}", "name": "Severance" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.False(registry.IsEmpty);
        Assert.Empty(registry.Entries);
        Assert.Equal(
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId),
            registry.Playlists[new UserSeedKey(userId, seedId)]);
    }

    [Fact]
    public void Save_WithPlaylistEntries_KeepsTheSchemaVersionAtOne()
    {
        // The playlist extension is additive: the schema version stays 1, so
        // files written before and after the change interoperate.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var registry = ProvenanceRegistry.Empty.WithPlaylist(
            new UserSeedKey(userId, seedId),
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId));

        ProvenanceRegistryFile.Save(FilePath(), registry);

        Assert.Contains("\"version\": 1", File.ReadAllText(FilePath()));
    }

    [Fact]
    public void Save_ReplacesTheExistingFileAndLeavesNoTempFileBehind()
    {
        ProvenanceRegistryFile.Save(FilePath(), SampleRegistry());
        ProvenanceRegistryFile.Save(FilePath(), ProvenanceRegistry.Empty);

        var loaded = ProvenanceRegistryFile.Load(FilePath());

        Assert.True(loaded.IsEmpty);
        Assert.False(File.Exists(FilePath() + ".tmp"));
    }

    [Fact]
    public void Save_CreatesAMissingDirectory()
    {
        var path = FilePath(Path.Combine("nested", "directory", ProvenanceRegistryFile.FileName));

        ProvenanceRegistryFile.Save(path, SampleRegistry());

        Assert.True(File.Exists(path));
        Assert.False(ProvenanceRegistryFile.Load(path).IsEmpty);
    }

    [Fact]
    public void EmptyRegistry_RoundTripsAsAnEmptyRegistry()
    {
        ProvenanceRegistryFile.Save(FilePath(), ProvenanceRegistry.Empty);

        var loaded = ProvenanceRegistryFile.Load(FilePath());

        Assert.True(loaded.IsEmpty);
    }

    [Fact]
    public void SavedFile_IsHumanReadableJsonNamingTheSources()
    {
        // The registry is inspected by hand on the NAS during migration checks:
        // the file must be readable JSON that names the sources.
        ProvenanceRegistryFile.Save(FilePath(), SampleRegistry());

        var text = File.ReadAllText(FilePath());

        Assert.Contains("\"version\"", text);
        Assert.Contains("\"collections\"", text);
        Assert.Contains("Horror", text);
        Assert.Contains("Severance", text);
    }
}
