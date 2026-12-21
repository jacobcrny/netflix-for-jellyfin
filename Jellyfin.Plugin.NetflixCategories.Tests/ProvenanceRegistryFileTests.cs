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
            .With(seedCollectionId, new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, new ProviderId(ProviderKind.Tvdb, "466439")));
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
    public void SaveThenLoad_RoundTripsPlaylistEntriesWithUserIds()
    {
        // Recommendation Playlist entries are keyed on (user, seed) and carry
        // the owning user's id; they round-trip beside the collection entries
        // without disturbing them.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var registry = SampleRegistry()
            .WithPlaylist(new PlaylistKey(userId, seedId), new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, null, userId));

        ProvenanceRegistryFile.Save(FilePath(), registry);

        var loaded = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(registry.Entries.Count, loaded.Entries.Count);
        Assert.Equal(registry.Playlists.Count, loaded.Playlists.Count);
        Assert.Equal(
            new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, null, userId),
            loaded.Playlists[new PlaylistKey(userId, seedId)]);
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
    public void Load_OldFileWithoutProviderIdLoadsTheEntryWithNullProviderId()
    {
        // Backward compatibility: registry files written before the provider-id
        // field existed load unchanged — the field simply reads as null, and the
        // entry stays valid.
        Directory.CreateDirectory(_directory);
        var collectionId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "collections": {
                "{{collectionId}}": { "source": "Seed", "name": "Severance", "seedId": "{{seedId}}" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId), registry.Entries[collectionId]);
        Assert.Null(registry.Entries[collectionId].ProviderId);
    }

    [Fact]
    public void Load_UnparseableProviderIdLoadsTheEntryWithNullProviderId()
    {
        // A provider id that no longer matches the wire format degrades to
        // null: the entry's ownership survives a corrupt poster hint.
        Directory.CreateDirectory(_directory);
        var collectionId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        File.WriteAllText(FilePath(), $$"""
            {
              "version": 1,
              "collections": {
                "{{collectionId}}": { "source": "Seed", "name": "Severance", "seedId": "{{seedId}}", "providerId": "rotten-1" }
              }
            }
            """);

        var registry = ProvenanceRegistryFile.Load(FilePath());

        Assert.Equal(new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId), registry.Entries[collectionId]);
        Assert.Null(registry.Entries[collectionId].ProviderId);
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
        Assert.Contains("tvdb-466439", text);
    }
}
