using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// Tests for the in-memory artifact-kind discriminator on
/// <see cref="ProvenanceSource"/>: the four-way taxonomy (Managed Collection /
/// legacy household Recommendation Collection / user-owned artifact) is stated
/// once, here, and the planners and adapter consult it instead of re-deriving
/// it from Kind and UserId. The registry file stays schema-free (ADR 0004):
/// the discriminator is computed, never persisted.
/// </summary>
public class ProvenanceSourceTests
{
    [Fact]
    public void ArtifactKind_ClassifiesACategorySourceAsAManagedCollection()
    {
        var source = new ProvenanceSource(ProvenanceSourceKind.Category, "Movies");

        Assert.Equal(ProvenanceArtifactKind.ManagedCollection, source.ArtifactKind);
        Assert.False(source.IsUserOwnedArtifact);
    }

    [Fact]
    public void ArtifactKind_ClassifiesAUserlessSeedSourceAsALegacyHouseholdCollection()
    {
        // A Seed source with no owning user is the 1.x-era household
        // Recommendation Collection the legacy migration removes.
        var source = new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", Guid.NewGuid());

        Assert.Equal(ProvenanceArtifactKind.LegacyHouseholdCollection, source.ArtifactKind);
        Assert.False(source.IsUserOwnedArtifact);
    }

    [Fact]
    public void ArtifactKind_ClassifiesAUserOwnedSeedSourceAsAUserOwnedArtifact()
    {
        // A Seed source with an owning user: a user-owned Recommendation
        // Collection or a playlist-era Recommendation Playlist — the registry
        // map holding the source decides which, never the fields.
        var source = new ProvenanceSource(ProvenanceSourceKind.Seed, "Severance", Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(ProvenanceArtifactKind.UserOwnedArtifact, source.ArtifactKind);
        Assert.True(source.IsUserOwnedArtifact);
    }
}
