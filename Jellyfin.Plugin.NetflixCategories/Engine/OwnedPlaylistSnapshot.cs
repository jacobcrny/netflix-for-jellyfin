namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// A plain snapshot of one of the plugin's OWNED Recommendation Playlists as it
/// exists — the registry side of reconciliation. Contains no Jellyfin types.
/// The snapshot's identity comes from the <see cref="ProvenanceRegistry"/>: the
/// caller projects registered entries onto the playlists that exist, so an
/// unregistered (hand-made) playlist never enters the planner's world.
/// </summary>
/// <param name="PlaylistId">The Jellyfin playlist artifact's id — the registry entry's <see cref="ProvenanceSource.PlaylistId"/>.</param>
/// <param name="Name">The playlist's current name.</param>
/// <param name="MemberIds">The playlist's current member ids, or null when the caller could not determine them. Unknown members cannot be proven to match the plan, so the planner treats them as differing and directs an Update — hand-edits to owned playlists are overwritten every run.</param>
/// <param name="UserId">The owning user's id, per the registry.</param>
/// <param name="SeedId">The id of the Seed item grounding the playlist, per the registry.</param>
public sealed record OwnedPlaylistSnapshot(
    Guid PlaylistId,
    string Name,
    IReadOnlyList<Guid>? MemberIds,
    Guid UserId,
    Guid SeedId);
