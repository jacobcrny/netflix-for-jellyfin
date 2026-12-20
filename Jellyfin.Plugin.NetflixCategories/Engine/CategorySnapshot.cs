namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// A plain snapshot of a configured Category's run-level state: its name and
/// whether it is enabled. Contains no Jellyfin types.
/// </summary>
/// <param name="Name">The Category's configured name.</param>
/// <param name="Enabled">Whether the Category takes part in runs; a Disabled Category is frozen.</param>
public sealed record CategorySnapshot(string Name, bool Enabled);
