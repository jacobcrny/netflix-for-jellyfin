namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// One playlist-era Recommendation Playlist for the ticket #50 migration to
/// delete: a registry-proven entry of <see cref="ProvenanceRegistry.Playlists"/>,
/// as planned by <see cref="PlaylistReconciliationPlanner.PlanPlaylistMigration"/>.
/// Playlists are superseded by Recommendation Collections (ADR 0004), so every
/// registered playlist is deleted and its registry entry dropped. The plan is
/// pure data — applying it (deleting the playlist and dropping its registry
/// entry) is the adapter's job.
/// </summary>
/// <param name="Key">The (user, seed) key of the registry entry to drop.</param>
/// <param name="PlaylistId">The id of the playlist artifact to delete; null for entries recorded before artifact ids existed — there is no artifact to delete, so the adapter drops the entry only, never name-matching a playlist.</param>
/// <param name="Source">The registered Seed-sourced provenance the playlist derives from; carries the display name for the deletion log.</param>
public sealed record PlaylistMigrationDeletion(PlaylistKey Key, Guid? PlaylistId, ProvenanceSource Source);