using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.NetflixCategories.ScheduledTasks;

/// <summary>
/// The single home of the plugin's data-directory name: every path the plugin
/// persists — the Provenance Registry and the materialized poster files — is
/// built from this constant, so the directory is named in exactly one place.
/// </summary>
internal static class PluginDataDirectory
{
    /// <summary>
    /// The data-directory name under the Jellyfin data path.
    /// </summary>
    public const string Name = "netflix-categories";

    /// <summary>
    /// Resolves the plugin's data directory for the given application paths.
    /// </summary>
    /// <param name="applicationPaths">The Jellyfin application paths.</param>
    /// <returns>The plugin's data directory.</returns>
    public static string Resolve(IApplicationPaths applicationPaths) => Path.Combine(applicationPaths.DataPath, Name);
}