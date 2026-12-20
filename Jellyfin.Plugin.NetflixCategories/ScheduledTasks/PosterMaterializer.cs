using Jellyfin.Plugin.NetflixCategories.Engine;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.ScheduledTasks;

/// <summary>
/// The one idempotent materialization path for Managed Collection posters:
/// writes poster bytes to disk only when they differ from the file already
/// there, re-points the collection's Primary image only when the file changed
/// or the image does not already reference it, and saves once — so
/// steady-state runs do no image work. Category tiles and Recommendation
/// Collection posters (a Seed's own poster, then TMDB, then Fanart.tv, then
/// the default tile) all route through here; only where the bytes come from
/// stays at the call site. The write/re-point decisions are pure
/// (<see cref="PosterMaterialization"/>); this class only performs them.
/// </summary>
internal sealed class PosterMaterializer
{
    private readonly IItemPersistenceService _itemPersistenceService;
    private readonly ILogger _logger;

    public PosterMaterializer(IItemPersistenceService itemPersistenceService, ILogger logger)
    {
        _itemPersistenceService = itemPersistenceService;
        _logger = logger;
    }

    /// <summary>
    /// Materializes one poster into the plugin data directory with the one
    /// idempotent discipline: the file is written only when the bytes differ
    /// from the copy already on disk, and the collection's Primary image is
    /// re-pointed only when the file changed or the image does not already
    /// reference it — so steady-state runs do no work. When the image is
    /// re-pointed, the collection is saved once; a non-null
    /// <paramref name="sourceLabel"/> names the resolved poster source
    /// ("Seed", "TMDB", "Fanart.tv") in the log line, while null stays silent
    /// (the category-tile path).
    /// </summary>
    /// <param name="collection">The Managed Collection whose Primary image is materialized.</param>
    /// <param name="imagePath">The poster file's path inside the plugin data directory.</param>
    /// <param name="bytes">The poster bytes to materialize.</param>
    /// <param name="width">The poster's width, recorded on the Primary image.</param>
    /// <param name="height">The poster's height, recorded on the Primary image.</param>
    /// <param name="sourceLabel">The resolved poster source for the log line, or null to stay silent.</param>
    /// <param name="cancellationToken">Run cancellation token.</param>
    public async Task MaterializeAsync(
        BoxSet collection,
        string imagePath,
        byte[] bytes,
        int width,
        int height,
        string? sourceLabel,
        CancellationToken cancellationToken)
    {
        var onDiskBytes = File.Exists(imagePath) ? File.ReadAllBytes(imagePath) : null;
        var currentPrimaryImagePath = collection.GetImageInfo(ImageType.Primary, 0)?.Path;
        var plan = PosterMaterialization.Plan(imagePath, bytes, onDiskBytes, currentPrimaryImagePath);

        // Deploy the poster to disk, idempotent by content, so a plugin
        // upgrade replaces whatever file is already on disk.
        if (plan.WriteFile)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(imagePath)!);
            File.WriteAllBytes(imagePath, bytes);
        }

        if (!plan.RepointPrimaryImage)
        {
            return;
        }

        collection.SetImage(new ItemImageInfo
        {
            Path = imagePath,
            Type = ImageType.Primary,
            Width = width,
            Height = height,
            DateModified = DateTime.UtcNow
        }, 0);

        await _itemPersistenceService.SaveImagesAsync(collection, cancellationToken).ConfigureAwait(false);
        if (sourceLabel is not null)
        {
            _logger.LogInformation("Applied the {Source} poster to Recommendation Collection {CollectionName}", sourceLabel, collection.Name);
        }
    }
}