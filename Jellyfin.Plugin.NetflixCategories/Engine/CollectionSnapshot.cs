namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// A plain snapshot of an existing Jellyfin collection, as seen by the
/// <see cref="ManagedCollectionPlanner"/>. Contains no Jellyfin types.
/// </summary>
/// <param name="Id">The collection's identifier.</param>
/// <param name="Name">The collection's current name.</param>
public sealed record CollectionSnapshot(Guid Id, string Name);
