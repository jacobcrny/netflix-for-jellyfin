using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.NetflixCategories.Configuration;
using Jellyfin.Plugin.NetflixCategories.Engine;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.ScheduledTasks;

/// <summary>
/// Scheduled task that builds Netflix-like Jellyfin collections. Thin adapter: queries
/// the library, maps items to engine snapshots, delegates selection to the
/// <see cref="CategoryEngine"/>, and applies its decisions through the Jellyfin APIs.
/// </summary>
public class BuildCategoriesTask : IScheduledTask
{
    private readonly IItemPersistenceService _itemPersistenceService;
    private readonly IApplicationPaths _applicationPaths;
    private readonly ICollectionManager _collectionManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly ILogger<BuildCategoriesTask> _logger;

    public BuildCategoriesTask(
        IItemPersistenceService itemPersistenceService,
        IApplicationPaths applicationPaths,
        ICollectionManager collectionManager,
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        ILogger<BuildCategoriesTask> logger)
    {
        _itemPersistenceService = itemPersistenceService;
        _applicationPaths = applicationPaths;
        _collectionManager = collectionManager;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _logger = logger;
    }

    public string Name => "Build Netflix Categories";

    public string Category => "Netflix Categories";

    public string Description => "Creates and synchronizes Netflix-like collections for movies and shows.";

    public string Key => "NetflixCategoriesBuild";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var categories = configuration.Categories.Length == 0 ? CategoryDefinition.GetDefaults() : configuration.Categories;
        var prefix = string.IsNullOrWhiteSpace(configuration.CollectionPrefix) ? "Netflix - " : configuration.CollectionPrefix;

        _logger.LogInformation("Building {Count} Netflix Categories collections", categories.Length);

        var libraryItems = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            IsVirtualItem = false,
            OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)]
        });

        var watchedIds = ComputeWatchedItemIds(libraryItems);
        var snapshots = ToSnapshots(libraryItems, watchedIds);

        var existingCollections = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = [BaseItemKind.BoxSet],
            IsVirtualItem = false
        }).OfType<BoxSet>().ToList();

        for (var index = 0; index < categories.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var category = categories[index];
            if (string.IsNullOrWhiteSpace(category.Name))
            {
                continue;
            }

            if (!CategoryEligibility.IsEligible(new CategorySnapshot(category.Name, category.Enabled)))
            {
                // A Disabled Category is frozen: skip it entirely so its Managed
                // Collection is neither synced nor touched in any way.
                _logger.LogDebug("Skipping Disabled Category {CategoryName}", category.Name);
                continue;
            }

            var collectionName = prefix + category.Name.Trim();
            var matches = CategoryEngine.SelectMatches(snapshots, ToRule(category), configuration.MaxItemsPerCategory, DateTime.UtcNow);

            var collection = existingCollections.FirstOrDefault(i => string.Equals(i.Name, collectionName, StringComparison.OrdinalIgnoreCase));
            if (collection is null)
            {
                collection = await _collectionManager.CreateCollectionAsync(new CollectionCreationOptions
                {
                    Name = collectionName,
                    IsLocked = true,
                    ItemIdList = matches.Select(i => i.Id.ToString("N")).ToArray()
                }).ConfigureAwait(false);

                existingCollections.Add(collection);
                _logger.LogInformation("Created collection {CollectionName} with {ItemCount} items", collectionName, matches.Count);
            }
            else
            {
                await SynchronizeCollectionAsync(collection, matches.Select(i => i.Id).ToArray(), configuration.RemoveItemsThatNoLongerMatch).ConfigureAwait(false);
            }

            await EnsureCollectionImageAsync(collection, category, cancellationToken).ConfigureAwait(false);

            progress.Report(((index + 1) / (double)categories.Length) * 100D);
        }

        progress.Report(100D);
        _logger.LogInformation("Finished building Netflix Categories collections");
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.DailyTrigger,
                TimeOfDayTicks = TimeSpan.FromHours(3).Ticks
            }
        ];
    }

    private async Task SynchronizeCollectionAsync(BoxSet collection, IReadOnlyCollection<Guid> desiredIds, bool removeStale)
    {
        var currentIds = collection.GetLinkedChildren().Select(i => i.Id).ToHashSet();
        var desired = desiredIds.ToHashSet();
        var idsToAdd = desired.Except(currentIds).ToList();

        if (idsToAdd.Count > 0)
        {
            await _collectionManager.AddToCollectionAsync(collection.Id, idsToAdd).ConfigureAwait(false);
        }

        if (removeStale)
        {
            var idsToRemove = currentIds.Except(desired).ToList();
            if (idsToRemove.Count > 0)
            {
                await _collectionManager.RemoveFromCollectionAsync(collection.Id, idsToRemove).ConfigureAwait(false);
            }
        }

        _logger.LogInformation("Synchronized collection {CollectionName}: {AddedCount} added", collection.Name, idsToAdd.Count);
    }

    private async Task EnsureCollectionImageAsync(BoxSet collection, CategoryDefinition category, CancellationToken cancellationToken)
    {
        var key = CategoryImages.GetKeyForCategory(category.Name);
        var directory = Path.Combine(_applicationPaths.DataPath, "netflix-categories");
        var imagePath = Path.Combine(directory, key + ".jpg");
        var bytes = CategoryImages.GetImageBytes(key);

        // Deploy the embedded image to disk, idempotent by content, so a
        // plugin upgrade replaces whatever file is already on disk.
        var wroteFile = false;
        if (!File.Exists(imagePath))
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(imagePath, bytes);
            wroteFile = true;
        }
        else
        {
            var existing = File.ReadAllBytes(imagePath);
            if (!existing.AsSpan().SequenceEqual(bytes))
            {
                File.WriteAllBytes(imagePath, bytes);
                wroteFile = true;
            }
        }

        var current = collection.GetImageInfo(ImageType.Primary, 0);
        if (!wroteFile && current is not null && string.Equals(current.Path, imagePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        collection.SetImage(new ItemImageInfo
        {
            Path = imagePath,
            Type = ImageType.Primary,
            Width = CategoryImages.Width,
            Height = CategoryImages.Height,
            DateModified = DateTime.UtcNow
        }, 0);

        await _itemPersistenceService.SaveImagesAsync(collection, cancellationToken).ConfigureAwait(false);
    }

    private static List<ItemSnapshot> ToSnapshots(IEnumerable<BaseItem> items, HashSet<Guid> watchedIds)
    {
        var snapshots = new List<ItemSnapshot>();
        foreach (var item in items)
        {
            var kind = item.GetBaseItemKind() switch
            {
                BaseItemKind.Movie => CategoryItemKind.Movie,
                BaseItemKind.Series => CategoryItemKind.Series,
                _ => (CategoryItemKind?)null
            };

            if (kind is not null)
            {
                snapshots.Add(new ItemSnapshot(item.Id, kind.Value, item.Name, item.Genres, item.Tags, item.PremiereDate, item.DateCreated, item.CommunityRating, watchedIds.Contains(item.Id)));
            }
        }

        return snapshots;
    }

    /// <summary>
    /// Computes the ids of items that at least one user has played (any-user Watched).
    /// Jellyfin 12.4 has no "played by any user" query, so play state is aggregated here:
    /// one batched user-data query per user for the candidate items, plus an episode
    /// rollup for series, because Jellyfin records playback on episodes rather than on
    /// the series itself. Partial/resumable playback counts as played: once anyone in
    /// the household has started a title, it is Watched for everyone.
    /// </summary>
    private HashSet<Guid> ComputeWatchedItemIds(IReadOnlyList<BaseItem> items)
    {
        var watched = new HashSet<Guid>();
        var users = _userManager.GetUsers().ToList();
        if (users.Count == 0 || items.Count == 0)
        {
            return watched;
        }

        foreach (var user in users)
        {
            foreach (var (itemId, userData) in _userDataManager.GetUserDataBatch(items, user))
            {
                if (HasAnyPlayback(userData))
                {
                    watched.Add(itemId);
                }
            }
        }

        var seriesIds = items
            .Where(item => item.GetBaseItemKind() == BaseItemKind.Series)
            .Select(item => item.Id)
            .ToHashSet();

        if (seriesIds.Count == 0)
        {
            return watched;
        }

        var episodes = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = [BaseItemKind.Episode],
            IsVirtualItem = false
        }).OfType<Episode>().Where(episode => seriesIds.Contains(episode.SeriesId)).ToList();

        if (episodes.Count == 0)
        {
            return watched;
        }

        var seriesIdByEpisodeId = episodes.ToDictionary(episode => episode.Id, episode => episode.SeriesId);
        foreach (var user in users)
        {
            foreach (var (episodeId, userData) in _userDataManager.GetUserDataBatch(episodes, user))
            {
                if (HasAnyPlayback(userData) && seriesIdByEpisodeId.TryGetValue(episodeId, out var seriesId))
                {
                    watched.Add(seriesId);
                }
            }
        }

        return watched;
    }

    private static bool HasAnyPlayback(UserItemData userData)
    {
        return userData.Played || userData.PlayCount > 0 || userData.PlaybackPositionTicks > 0;
    }

    private static CategoryRule ToRule(CategoryDefinition category) => new(
        category.ItemType,
        category.Genres,
        category.Tags,
        category.MaxAgeDays,
        category.MinCommunityRating,
        category.SortBy,
        category.ExcludeGenres,
        category.ExcludeTags,
        category.YearMin,
        category.YearMax,
        category.UnwatchedOnly);
}
