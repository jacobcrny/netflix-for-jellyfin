using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// External-behaviour tests for the provenance registry's playlist registration
/// seam: <see cref="ProvenanceRegistry.WithPlaylist"/> requires its source to
/// carry the key's user and Seed ids, because the state file persists the
/// source's own id fields and a load rebuilds the key from them — a mismatched
/// source would be silently re-keyed on the next load. Pure records only — no
/// Jellyfin types or mocks are involved.
/// </summary>
public class ProvenanceRegistryTests
{
    [Fact]
    public void WithPlaylist_RegistersAMatchingSeedSourceUnderTheKey()
    {
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var source = new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, userId);

        var registry = ProvenanceRegistry.Empty.WithPlaylist(new PlaylistKey(userId, seedId), source);

        Assert.Equal(source, registry.Playlists[new PlaylistKey(userId, seedId)]);
    }

    [Fact]
    public void WithPlaylist_FailsFastWhenTheSourceCarriesADifferentUser()
    {
        // The key names one user's playlist; a source carrying another user's
        // id would be persisted under the key but re-keyed to its own user on
        // the next load. Fail fast at the seam instead.
        var keyUser = Guid.NewGuid();
        var otherUser = Guid.NewGuid();
        var seedId = Guid.NewGuid();

        var ex = Assert.Throws<ArgumentException>(() =>
            ProvenanceRegistry.Empty.WithPlaylist(
                new PlaylistKey(keyUser, seedId),
                new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", seedId, otherUser)));

        Assert.Contains(keyUser.ToString(), ex.Message);
    }

    [Fact]
    public void WithPlaylist_FailsFastWhenTheSourceCarriesADifferentSeed()
    {
        // Same re-keying hazard on the seed axis: the persisted source's Seed
        // id would move the entry to a different key on the next load.
        var userId = Guid.NewGuid();
        var keySeed = Guid.NewGuid();
        var otherSeed = Guid.NewGuid();

        var ex = Assert.Throws<ArgumentException>(() =>
            ProvenanceRegistry.Empty.WithPlaylist(
                new PlaylistKey(userId, keySeed),
                new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", otherSeed, userId)));

        Assert.Contains(keySeed.ToString(), ex.Message);
    }

    [Fact]
    public void WithPlaylist_FailsFastWhenTheSourceIsNotAPlaylistSource()
    {
        // A Category-kind source has no owning user and no Seed; however it
        // reaches this call, it can never be a playlist entry's provenance.
        var userId = Guid.NewGuid();
        var seedId = Guid.NewGuid();

        var ex = Assert.Throws<ArgumentException>(() =>
            ProvenanceRegistry.Empty.WithPlaylist(
                new PlaylistKey(userId, seedId),
                new ProvenanceSource(ProvenanceSourceKind.Category, "Horror")));

        Assert.Contains(userId.ToString(), ex.Message);
    }
}
