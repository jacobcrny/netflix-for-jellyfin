namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// A plain snapshot of a configured Category's run-level state: its name,
/// whether it is enabled, and its rules. Contains no Jellyfin types.
/// </summary>
/// <param name="Name">The Category's configured name.</param>
/// <param name="Enabled">Whether the Category takes part in runs; a Disabled Category is frozen.</param>
/// <param name="Rule">The Category's rules, carried so the <see cref="ManagedCollectionPlanner"/> can stamp them onto the plans that direct membership computation (a Category Create or a sync Keep); null when the caller has no rules to carry.</param>
public sealed record CategorySnapshot(string Name, bool Enabled, CategoryRule? Rule = null);
