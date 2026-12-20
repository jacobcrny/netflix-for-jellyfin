using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.NetflixCategories.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.ScheduledTasks;

/// <summary>
/// Scheduled task that builds Netflix-like Jellyfin collections.
/// </summary>
public class BuildCategoriesTask : IScheduledTask
{
    private readonly IItemPersistenceService _itemPersistenceService;
    private readonly IApplicationPaths _applicationPaths;
    private readonly ICollectionManager _collectionManager;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<BuildCategoriesTask> _logger;

    public BuildCategoriesTask(
        IItemPersistenceService itemPersistenceService,
        IApplicationPaths applicationPaths,
        ICollectionManager collectionManager,
        ILibraryManager libraryManager,
        ILogger<BuildCategoriesTask> logger)
    {
        _itemPersistenceService = itemPersistenceService;
        _applicationPaths = applicationPaths;
        _collectionManager = collectionManager;
        _libraryManager = libraryManager;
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
        var maxItems = Math.Clamp(configuration.MaxItemsPerCategory, 1, 500);
        var prefix = string.IsNullOrWhiteSpace(configuration.CollectionPrefix) ? "Netflix - " : configuration.CollectionPrefix;

        _logger.LogInformation("Building {Count} Netflix Categories collections", categories.Length);

        var libraryItems = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            IsVirtualItem = false,
            OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)]
        });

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

            var collectionName = prefix + category.Name.Trim();
            var matches = SelectMatches(libraryItems, category)
                .Take(maxItems)
                .ToList();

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
                await SynchronizeCollectionAsync(collection, matches, configuration.RemoveItemsThatNoLongerMatch).ConfigureAwait(false);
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

    private async Task SynchronizeCollectionAsync(BoxSet collection, IReadOnlyCollection<BaseItem> desiredItems, bool removeStale)
    {
        var currentIds = collection.GetLinkedChildren().Select(i => i.Id).ToHashSet();
        var desiredIds = desiredItems.Select(i => i.Id).ToHashSet();
        var idsToAdd = desiredIds.Except(currentIds).ToList();

        if (idsToAdd.Count > 0)
        {
            await _collectionManager.AddToCollectionAsync(collection.Id, idsToAdd).ConfigureAwait(false);
        }

        if (removeStale)
        {
            var idsToRemove = currentIds.Except(desiredIds).ToList();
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

    private static IEnumerable<BaseItem> SelectMatches(IEnumerable<BaseItem> items, CategoryDefinition category)
    {
        var filtered = items.Where(item => MatchesItemType(item, category.ItemType)
            && MatchesAny(item.Genres, category.Genres)
            && MatchesAny(item.Tags, category.Tags)
            && MatchesAge(item, category.MaxAgeDays)
            && MatchesRating(item, category.MinCommunityRating));

        return string.Equals(category.SortBy, "CommunityRating", StringComparison.OrdinalIgnoreCase)
            ? filtered.OrderByDescending(i => i.CommunityRating ?? 0).ThenByDescending(GetPremiereOrCreatedDate)
            : filtered.OrderByDescending(GetPremiereOrCreatedDate).ThenByDescending(i => i.CommunityRating ?? 0);
    }

    private static bool MatchesItemType(BaseItem item, string itemType)
    {
        return itemType.Trim().ToLowerInvariant() switch
        {
            "movie" or "movies" => item.GetBaseItemKind() == BaseItemKind.Movie,
            "series" or "show" or "shows" => item.GetBaseItemKind() == BaseItemKind.Series,
            _ => item.GetBaseItemKind() is BaseItemKind.Movie or BaseItemKind.Series
        };
    }

    private static bool MatchesAny(IReadOnlyCollection<string> itemValues, IReadOnlyCollection<string> configuredValues)
    {
        if (configuredValues.Count == 0)
        {
            return true;
        }

        return itemValues.Any(itemValue => configuredValues.Any(configuredValue => string.Equals(itemValue, configuredValue, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool MatchesAge(BaseItem item, int? maxAgeDays)
    {
        if (!maxAgeDays.HasValue)
        {
            return true;
        }

        var date = GetPremiereOrCreatedDate(item);
        return date >= DateTime.UtcNow.AddDays(-maxAgeDays.Value);
    }

    private static bool MatchesRating(BaseItem item, float? minimumRating)
    {
        return !minimumRating.HasValue || (item.CommunityRating.HasValue && item.CommunityRating.Value >= minimumRating.Value);
    }

    private static DateTime GetPremiereOrCreatedDate(BaseItem item)
    {
        return item.PremiereDate ?? item.DateCreated;
    }
}
