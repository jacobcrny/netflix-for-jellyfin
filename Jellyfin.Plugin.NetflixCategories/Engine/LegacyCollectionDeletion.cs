namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// One legacy household Recommendation Collection for the migration to
/// delete: a registry-proven Seed-sourced entry, as planned by
/// <see cref="ManagedCollectionPlanner.PlanLegacyMigration"/>. The plan is
/// pure data — applying it (deleting the collection and dropping its registry
/// entry) is the adapter's job.
/// </summary>
/// <param name="CollectionId">The id of the legacy collection to delete and of the registry entry to drop.</param>
/// <param name="Source">The registered Seed-sourced provenance the collection derives from; carries the display name for the deletion log.</param>
public sealed record LegacyCollectionDeletion(Guid CollectionId, ProvenanceSource Source);