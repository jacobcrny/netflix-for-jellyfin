using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.NetflixCategories.Configuration;
using Jellyfin.Plugin.NetflixCategories.Engine;
using Jellyfin.Plugin.NetflixCategories.ExternalPosters;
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
/// <see cref="CategoryEngine"/>, and applies the planners' lifecycle plans through
/// the Jellyfin APIs. The plans carry the lifecycle decisions — sync, freeze, and
/// empty-Seed suppression — so the adapter executes them and decides nothing.
/// </summary>
public class BuildCategoriesTask : IScheduledTask
{
    private readonly IApplicationPaths _applicationPaths;
    private readonly ICollectionManager _collectionManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly ILogger<BuildCategoriesTask> _logger;
    private readonly PosterMaterializer _posterMaterializer;

    /// <remarks>
    /// <see cref="PosterMaterializer"/> is deliberately constructed here rather
    /// than injected: it is an internal, container-unregistered helper, and both
    /// of its inputs — <c>IItemPersistenceService</c> and the logger — are
    /// themselves constructor-injected above, so the dependency is visible to
    /// the reader without adding container registrations for an internal module.
    /// </remarks>
    public BuildCategoriesTask(
        IItemPersistenceService itemPersistenceService,
        IApplicationPaths applicationPaths,
        ICollectionManager collectionManager,
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        ILogger<BuildCategoriesTask> logger)
    {
        _applicationPaths = applicationPaths;
        _collectionManager = collectionManager;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _logger = logger;
        _posterMaterializer = new PosterMaterializer(itemPersistenceService, logger);
    }

    public string Name => "Build Netflix Categories";

    public string Category => "Netflix Categories";

    public string Description => "Creates and synchronizes Netflix-like collections for movies and shows.";

    public string Key => "NetflixCategoriesBuild";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration ?? new PluginConfiguration();

        // One reference time per run: every planner and every membership
        // computation below reads this pinned instant, so a run's Random
        // reshuffles and age filters share one "now" and the run is
        // reproducible (issue #26). The planners stay pure — they receive
        // "now", they never read a clock.
        var now = DateTime.UtcNow;

        // An emptied Categories list is honored as configured (issue #26): it
        // plans no Category collections and the registered ones become
        // Orphaned Collections — cleanup executes per the EnableOrphanCleanup
        // toggle. The default catalog is not resurrected inside the adapter.
        var categories = configuration.Categories;

        _logger.LogInformation("Building {Count} Netflix Categories collections", categories.Length);

        var libraryItems = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            IsVirtualItem = false,
            OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)]
        });

        var watchState = FetchWatchState(libraryItems);
        var personNamesByItem = ComputePersonNames(libraryItems);
        var snapshots = ToSnapshots(libraryItems, watchState, personNamesByItem);

        var existingBoxesets = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = [BaseItemKind.BoxSet],
            IsVirtualItem = false
        }).OfType<BoxSet>().ToList();
        var boxesetsById = existingBoxesets.ToDictionary(boxset => boxset.Id);

        // The provenance registry is the only ownership mechanism. A missing or
        // corrupt file loads as empty, which opens the first-run migration window;
        // the migration rules are idempotent, so a lost registry re-migrates safely.
        var registryPath = Path.Combine(PluginDataDirectory.Resolve(_applicationPaths), ProvenanceRegistryFile.FileName);
        var registry = ProvenanceRegistryFile.Load(registryPath);
        _logger.LogInformation("Provenance registry holds {Count} registered collections", registry.Entries.Count);

        var recommendationsEnabled = configuration.EnableRecommendationCollections;

        // Per-user Recommendation Playlist planning (ticket #37) replaces the
        // household Recommendation Collections path. The per-user User-Watched
        // state and playlist delivery land in ticket #39; until then the
        // planner runs with no user state and plans nothing, and the
        // managed-collection planner receives no Seed plans.
        var playlistPlans = RecommendationPlanner.Plan(
            snapshots,
            [],
            new RecommendationSettings(recommendationsEnabled, configuration.RecommendationSeedCount, configuration.RecommendationLookbackDays),
            configuration.MaxItemsPerCategory,
            now,
            _logger);
        _logger.LogInformation("Planning {Count} Recommendation Playlists", playlistPlans.Count);

        var context = new BuildContext(snapshots, [], boxesetsById, configuration, now);
        var categorySnapshots = categories
            .Where(category => !string.IsNullOrWhiteSpace(category.Name))
            .Select(category => new CategorySnapshot(category.Name, category.Enabled, CategoryRuleTranslation.Translate(category)))
            .ToList();
        var collectionSnapshots = existingBoxesets
            .Select(boxset => new CollectionSnapshot(boxset.Id, boxset.Name))
            .ToList();
        var plan = ManagedCollectionPlanner.Plan(registry, categorySnapshots, collectionSnapshots, [], recommendationsEnabled, snapshots.Select(snapshot => snapshot.Id).ToList());

        for (var index = 0; index < plan.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            registry = await ApplyPlanAsync(plan[index], context, registry, cancellationToken).ConfigureAwait(false);
            progress.Report(((index + 1) / (double)plan.Count) * 100D);
        }

        registry = PruneStaleRegistryEntries(registry, context);

        // Saved once at the end of the run, atomically. A crash mid-run loses the
        // registrations, and the next run re-migrates idempotently.
        try
        {
            ProvenanceRegistryFile.Save(registryPath, registry);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save the provenance registry; the next run will re-migrate from the library");
        }

        progress.Report(100D);
        _logger.LogInformation("Finished building Netflix Categories collections");
    }

    /// <summary>
    /// Per-run state shared while applying the lifecycle plan: the library
    /// snapshot, the current Seed plans, the collections by id, the
    /// configuration, and the run's single pinned reference time — every
    /// membership computation in the run reads <see cref="Now"/>, so one run
    /// shares one "now" (issue #26).
    /// </summary>
    private sealed record BuildContext(
        List<ItemSnapshot> Snapshots,
        IReadOnlyList<RecommendationCollectionPlan> SeedPlans,
        Dictionary<Guid, BoxSet> BoxesetsById,
        PluginConfiguration Configuration,
        DateTime Now);

    /// <summary>
    /// Applies one planned lifecycle action and returns the updated registry:
    /// rename-adopt and adopt register existing collections, create registers the
    /// new collection, keep re-records the registration — syncing membership only
    /// when the plan states Sync intent — and delete removes the collection and
    /// drops its registry entry when orphan cleanup is enabled (ticket #11
    /// executes Orphaned Collection cleanup behind the EnableOrphanCleanup
    /// toggle). The plans carry the lifecycle decisions; this adapter executes
    /// them and re-derives nothing.
    /// </summary>
    private Task<ProvenanceRegistry> ApplyPlanAsync(
        ManagedCollectionPlan managed,
        BuildContext context,
        ProvenanceRegistry registry,
        CancellationToken cancellationToken)
    {
        // Exhaustive switch expression over every ManagedCollectionOutcome — the
        // only C# construct the compiler checks for exhaustiveness. There is
        // deliberately no discard arm: a sixth outcome breaks the build (CS8509,
        // escalated to an error in the project file) instead of silently falling
        // into the destructive Delete arm, and an out-of-range outcome throws
        // SwitchExpressionException at runtime instead of deleting anything.
        // CS8524 (unnamed enum values) is suppressed for the same reason: the
        // planner only ever produces named outcomes, and any out-of-range value
        // fails fast at runtime rather than reaching the Delete arm.
#pragma warning disable CS8524
        return managed.Outcome switch
        {
            ManagedCollectionOutcome.RenameAdopt => ApplyRenameAdoptAsync(managed, context, registry, cancellationToken),
            ManagedCollectionOutcome.Adopt => ApplyAdoptAsync(managed, context, registry, cancellationToken),
            ManagedCollectionOutcome.Create => ApplyCreateAsync(managed, context, registry, cancellationToken),
            ManagedCollectionOutcome.Keep => ApplyKeepAsync(managed, context, registry, cancellationToken),
            ManagedCollectionOutcome.Delete => ApplyDeleteAsync(managed, context, registry),
        };
#pragma warning restore CS8524
    }

    /// <summary>
    /// RenameAdopt: renames the legacy-prefixed collection to its Category name,
    /// then adopts and registers it.
    /// </summary>
    private async Task<ProvenanceRegistry> ApplyRenameAdoptAsync(
        ManagedCollectionPlan managed,
        BuildContext context,
        ProvenanceRegistry registry,
        CancellationToken cancellationToken)
    {
        var collection = context.BoxesetsById[managed.CollectionId!.Value];
        var previousName = collection.Name;
        collection.Name = managed.CollectionName;
        await collection.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Renamed collection '{PreviousName}' to '{CollectionName}' and adopted it into the provenance registry", previousName, managed.CollectionName);
        await EnsureTileImageAsync(collection, CategoryImages.GetKeyForCategory(managed.Source.Name), cancellationToken).ConfigureAwait(false);
        return registry.With(collection.Id, managed.Source);
    }

    /// <summary>
    /// Adopt: registers an existing collection under its Category as-is.
    /// </summary>
    private async Task<ProvenanceRegistry> ApplyAdoptAsync(
        ManagedCollectionPlan managed,
        BuildContext context,
        ProvenanceRegistry registry,
        CancellationToken cancellationToken)
    {
        var collection = context.BoxesetsById[managed.CollectionId!.Value];
        _logger.LogInformation("Adopted existing collection {CollectionName} into the provenance registry", managed.CollectionName);
        await EnsureTileImageAsync(collection, CategoryImages.GetKeyForCategory(managed.Source.Name), cancellationToken).ConfigureAwait(false);
        return registry.With(collection.Id, managed.Source);
    }

    /// <summary>
    /// Create: creates a fresh Managed Collection for the source's current
    /// membership and registers it. Empty-Seed suppression is the planner's
    /// decision (issue #16, ADR 0001): a Seed with zero matching candidates
    /// yields no Create plan, so every Create plan reaching here carries the
    /// membership to materialize.
    /// </summary>
    private async Task<ProvenanceRegistry> ApplyCreateAsync(
        ManagedCollectionPlan managed,
        BuildContext context,
        ProvenanceRegistry registry,
        CancellationToken cancellationToken)
    {
        var memberIds = ResolveMemberIds(managed, context);

        var collection = await _collectionManager.CreateCollectionAsync(new CollectionCreationOptions
        {
            Name = managed.CollectionName,
            IsLocked = true,
            ItemIdList = memberIds.Select(id => id.ToString("N")).ToArray()
        }).ConfigureAwait(false);

        context.BoxesetsById[collection.Id] = collection;
        _logger.LogInformation("Created collection {CollectionName} with {ItemCount} items", managed.CollectionName, memberIds.Count);
        // Category collections carry their category tile; Recommendation
        // Collections (Seed sources) carry their Seed's poster, falling back
        // through TMDB and Fanart.tv to the default tile when no poster
        // resolves.
        if (managed.Source.Kind == CollectionSourceKind.Category)
        {
            await EnsureTileImageAsync(collection, CategoryImages.GetKeyForCategory(managed.Source.Name), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await EnsureSeedPosterImageAsync(collection, managed.Source, context.Configuration, cancellationToken).ConfigureAwait(false);
        }

        return registry.With(collection.Id, managed.Source);
    }

    /// <summary>
    /// Keep: re-records the registration. The plan states what the keep means —
    /// the adapter executes, it does not re-derive: a Sync plan aligns
    /// membership with the source's current state; a Freeze plan is never
    /// synchronized. A frozen Recommendation Collection (its Seed item was
    /// deleted from the library) still has its poster resolved through the
    /// external fallback chain and its registration re-recorded; a Disabled
    /// Category's collection is left untouched in every way.
    /// </summary>
    private async Task<ProvenanceRegistry> ApplyKeepAsync(
        ManagedCollectionPlan managed,
        BuildContext context,
        ProvenanceRegistry registry,
        CancellationToken cancellationToken)
    {
        var collection = context.BoxesetsById[managed.CollectionId!.Value];

        if (managed.KeepIntent != ManagedCollectionKeepIntent.Sync)
        {
            // Fail-safe: only an explicit Sync plan synchronizes. The planner
            // states the intent on every Keep, so this branch is the Freeze
            // decision the plan made — not a state re-derived at execution.
            if (managed.Source.Kind == CollectionSourceKind.Seed)
            {
                // A Recommendation Collection whose Seed item was deleted from
                // the library stays frozen: there is no Seed left to recompute
                // members from — mirroring the Disabled-Category freeze. The
                // poster is still resolved (the registry carries the Seed's
                // provider id), and the registration is re-recorded.
                _logger.LogInformation("Recommendation Collection {CollectionName}: Seed {SeedId} is gone from the library; keeping the collection frozen", collection.Name, managed.Source.SeedId);
                await EnsureSeedPosterImageAsync(collection, managed.Source, context.Configuration, cancellationToken).ConfigureAwait(false);
                return registry.With(collection.Id, managed.Source);
            }

            // A Disabled Category is frozen: its Managed Collection is
            // neither synchronized nor touched in any way.
            _logger.LogDebug("Skipping Disabled Category {CategoryName}", managed.Source.Name);
            return registry;
        }

        var memberIds = ResolveMemberIds(managed, context);
        await SynchronizeCollectionAsync(collection, memberIds, context.Configuration.RemoveItemsThatNoLongerMatch).ConfigureAwait(false);
        // Category collections carry their category tile; Recommendation
        // Collections (Seed sources) carry their Seed's poster, falling back
        // through TMDB and Fanart.tv to the default tile when no poster
        // resolves.
        if (managed.Source.Kind == CollectionSourceKind.Category)
        {
            await EnsureTileImageAsync(collection, CategoryImages.GetKeyForCategory(managed.Source.Name), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await EnsureSeedPosterImageAsync(collection, managed.Source, context.Configuration, cancellationToken).ConfigureAwait(false);
        }

        return registry.With(collection.Id, managed.Source);
    }

    /// <summary>
    /// Delete: removes the Orphaned Collection and drops its registry entry when
    /// orphan cleanup is enabled.
    /// </summary>
    private async Task<ProvenanceRegistry> ApplyDeleteAsync(
        ManagedCollectionPlan managed,
        BuildContext context,
        ProvenanceRegistry registry)
    {
        // Orphaned Collection: its Category was removed from configuration,
        // or its Seed aged out of the lookback window. Execution is gated by
        // the global EnableOrphanCleanup toggle (default on); when it is off,
        // nothing is deleted and the collection is kept for inspection.
        if (!context.Configuration.EnableOrphanCleanup)
        {
            _logger.LogInformation("Orphan cleanup is disabled; keeping Orphaned Collection {CollectionName} ({CollectionId}) — no deletion performed", managed.CollectionName, managed.CollectionId);
            return registry;
        }

        if (managed.CollectionId is not { } collectionId)
        {
            // Defensive: a Delete plan always targets a registered collection id.
            return registry;
        }

        var reason = managed.Source.Kind == CollectionSourceKind.Category
            ? "its Category was removed from configuration"
            : "its Seed aged out of the lookback window";

        // Re-verify the collection still exists before deleting: it may have
        // been hand-deleted since the run's library snapshot. Either way the
        // registry entry is dropped — a delete for a collection that is
        // already gone simply removes the stale entry.
        if (context.BoxesetsById.TryGetValue(collectionId, out var orphan))
        {
            _libraryManager.DeleteItem(orphan, new DeleteOptions());
            _logger.LogInformation("Deleted Orphaned Collection {CollectionName} ({CollectionId}): {Reason}", orphan.Name, collectionId, reason);
        }
        else
        {
            _logger.LogInformation("Orphaned Collection {CollectionName} ({CollectionId}) no longer exists; dropped its stale registry entry ({Reason})", managed.CollectionName, collectionId, reason);
        }

        return registry.Without(collectionId);
    }

    /// <summary>
    /// Resolves the member ids a Managed Collection should hold for its source —
    /// the single place the adapter resolves BoxSet membership: the Category's
    /// current Matches for a category source, or the Seed's ranked members for a
    /// Recommendation Collection. Called only for plans that direct membership
    /// computation (a Category Create or a sync Keep), where the planner
    /// guarantees the stamped rule and the Seed's presence in the current plan.
    /// </summary>
    private IReadOnlyList<Guid> ResolveMemberIds(ManagedCollectionPlan managed, BuildContext context)
    {
        if (managed.Source.Kind == CollectionSourceKind.Category)
        {
            // The planner stamps the rule onto every plan that directs membership
            // computation, so a category source always resolves here.
            var matches = CategoryEngine.SelectMatches(context.Snapshots, managed.Rule!, context.Configuration.MaxItemsPerCategory, context.Now);
            return matches.Select(item => item.Id).ToList();
        }

        // The planner only emits a Create or a sync Keep for a Seed that is in
        // the current plan, so the Seed's ranked members always resolve here.
        return context.SeedPlans.First(seedPlan => seedPlan.SeedId == managed.Source.SeedId).MemberIds;
    }

    /// <summary>
    /// Drops registry entries whose collection no longer exists — stale
    /// registrations left behind when a managed collection was deleted by hand or
    /// re-created under a new id. Executed cleanups have already dropped their
    /// entries via <see cref="ProvenanceRegistry.Without"/>, and delete-planned
    /// entries whose collection was hand-deleted out from under the plugin are
    /// stale too, so every entry whose collection is absent from the run's
    /// library snapshot is pruned, regardless of plan.
    /// </summary>
    private ProvenanceRegistry PruneStaleRegistryEntries(ProvenanceRegistry registry, BuildContext context)
    {
        var liveIds = context.BoxesetsById.Keys.ToHashSet();

        var pruned = registry;
        foreach (var collectionId in registry.Entries.Keys.ToList())
        {
            if (liveIds.Contains(collectionId))
            {
                continue;
            }

            pruned = pruned.Without(collectionId);
            _logger.LogInformation("Removed stale provenance registry entry for collection {CollectionId} (collection no longer exists)", collectionId);
        }

        return pruned;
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

    /// <summary>
    /// Ensures a Managed Collection's embedded tile — a category tile or the
    /// default tile — by routing its bytes through the one poster
    /// materialization path (<see cref="PosterMaterializer"/>): written to
    /// disk only when the bytes differ, the Primary image re-pointed only
    /// when the file changed or the image does not already reference it,
    /// saved once. Idempotent by content, so a plugin upgrade replaces
    /// whatever file is already on disk and steady-state runs do no work.
    /// </summary>
    private Task EnsureTileImageAsync(BoxSet collection, string imageKey, CancellationToken cancellationToken)
    {
        var imagePath = Path.Combine(PluginDataDirectory.Resolve(_applicationPaths), imageKey + ".jpg");
        return _posterMaterializer.MaterializeAsync(
            collection,
            imagePath,
            CategoryImages.GetImageBytes(imageKey),
            CategoryImages.Width,
            CategoryImages.Height,
            sourceLabel: null,
            cancellationToken);
    }

    /// <summary>
    /// Applies a Recommendation Collection's poster, trying sources in order
    /// until one resolves:
    /// <list type="number">
    /// <item>the Seed's own Primary image, when the Seed item is still in the
    /// library and its poster resolves to a local file;</item>
    /// <item>TMDB, gated on the optional <c>TmdbApiKey</c> configuration — an
    /// exact provider-id lookup, else a title+year search;</item>
    /// <item>Fanart.tv, keyed by the installed Fanart plugin's own personal API
    /// key (auto-read, best-effort) — looked up by the Seed's provider id;</item>
    /// <item>the default tile, the last resort.</item>
    /// </list>
    /// Every source materializes into the same <c>seed-{SeedId}.jpg</c> file
    /// through the one poster materialization path
    /// (<see cref="PosterMaterializer"/>), so steady-state runs do no work
    /// and a local Seed poster that appears later wins over an external one.
    /// </summary>
    private async Task EnsureSeedPosterImageAsync(BoxSet collection, CollectionSource source, PluginConfiguration configuration, CancellationToken cancellationToken)
    {
        var imagePath = Path.Combine(PluginDataDirectory.Resolve(_applicationPaths), "seed-" + source.SeedId + ".jpg");

        // 1. The Seed's own poster, when it resolves to a local file.
        var seedImage = ResolveSeedImage(source.SeedId);
        if (seedImage is not null)
        {
            await _posterMaterializer.MaterializeAsync(collection, imagePath, File.ReadAllBytes(seedImage.Path), seedImage.Width, seedImage.Height, "Seed", cancellationToken).ConfigureAwait(false);
            return;
        }

        // 2. TMDB, gated on the configured key: no key, no calls.
        if (!string.IsNullOrWhiteSpace(configuration.TmdbApiKey))
        {
            _logger.LogDebug("Recommendation Collection {CollectionName}: resolving the poster from TMDB", collection.Name);
            var tmdbBytes = await TmdbPosterClient.FindPosterAsync(source.ProviderId, source.Name, configuration.TmdbApiKey, cancellationToken).ConfigureAwait(false);
            if (tmdbBytes is not null)
            {
                await _posterMaterializer.MaterializeAsync(collection, imagePath, tmdbBytes, TmdbPosterClient.PosterWidth, TmdbPosterClient.PosterHeight, "TMDB", cancellationToken).ConfigureAwait(false);
                return;
            }

            _logger.LogDebug("TMDB resolved no poster for Recommendation Collection {CollectionName}", collection.Name);
        }

        // 3. Fanart.tv, keyed by the installed Fanart plugin's own personal API
        // key: absent, unreadable, or empty, the source is skipped.
        var fanartKey = FanartPosterClient.ResolvePersonalApiKey(Path.Combine(_applicationPaths.DataPath, "plugins", "configurations"), _logger);
        if (fanartKey is not null)
        {
            _logger.LogDebug("Recommendation Collection {CollectionName}: resolving the poster from Fanart.tv", collection.Name);
            var fanartBytes = await FanartPosterClient.FindPosterAsync(source.ProviderId, fanartKey, _logger, cancellationToken).ConfigureAwait(false);
            if (fanartBytes is not null)
            {
                // The Fanart API response carries no image dimensions; the
                // collection's Primary image is refreshed on the next library
                // scan, so 0x0 is the honest placeholder.
                await _posterMaterializer.MaterializeAsync(collection, imagePath, fanartBytes, 0, 0, "Fanart.tv", cancellationToken).ConfigureAwait(false);
                return;
            }

            _logger.LogDebug("Fanart.tv resolved no poster for Recommendation Collection {CollectionName}", collection.Name);
        }

        // 4. Last resort: the default tile, so every collection stays visually
        // present — never broken.
        _logger.LogInformation("Recommendation Collection {CollectionName}: no poster could be resolved (Seed {SeedId}); applying the default tile", collection.Name, source.SeedId);
        await EnsureTileImageAsync(collection, CategoryImages.DefaultImageKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves a Seed's Primary image to a local file that exists on disk: the
    /// Seed item must still be in the library, and a remote-only or missing
    /// image does not resolve. Null when the Seed is gone or its poster is not
    /// locally usable.
    /// </summary>
    private ItemImageInfo? ResolveSeedImage(Guid? seedId)
    {
        if (seedId is not { } id)
        {
            return null;
        }

        var seed = _libraryManager.GetItemById(id);
        if (seed is null)
        {
            _logger.LogDebug("Seed {SeedId} no longer exists in the library", id);
            return null;
        }

        var imageInfo = seed.GetImageInfo(ImageType.Primary, 0);
        if (imageInfo is not null && !string.IsNullOrWhiteSpace(imageInfo.Path) && File.Exists(imageInfo.Path))
        {
            return imageInfo;
        }

        _logger.LogDebug("Seed {SeedId} has no Primary image usable as a local file ({Path})", id, imageInfo?.Path ?? "none");
        return null;
    }

    private static List<ItemSnapshot> ToSnapshots(
        IEnumerable<BaseItem> items,
        WatchedState watchState,
        IReadOnlyDictionary<Guid, IReadOnlyList<string>> personNamesByItem)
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
                watchState.LastPlayedById.TryGetValue(item.Id, out var lastPlayed);
                personNamesByItem.TryGetValue(item.Id, out var persons);
                snapshots.Add(new ItemSnapshot(
                    item.Id,
                    kind.Value,
                    item.Name,
                    item.Genres,
                    item.Tags,
                    item.PremiereDate,
                    item.DateCreated,
                    item.CommunityRating,
                    watchState.WatchedIds.Contains(item.Id),
                    lastPlayed,
                    persons));
            }
        }

        return snapshots;
    }

    /// <summary>
    /// Fetches the per-user playback records for the candidate items and hands
    /// them to the <see cref="WatchedPolicy"/>: the engine decides Watched
    /// state, this method only fetches. Jellyfin 12.4 has no "played by any
    /// user" query, so the adapter queries user data per user — once for the
    /// candidate items, once for the episodes of the candidate series — and the
    /// engine aggregates.
    /// </summary>
    private WatchedState FetchWatchState(IReadOnlyList<BaseItem> items)
    {
        var candidates = new List<WatchCandidate>();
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
                candidates.Add(new WatchCandidate(item.Id, kind.Value));
            }
        }

        var users = _userManager.GetUsers().ToList();
        if (users.Count == 0 || items.Count == 0)
        {
            return WatchedPolicy.Compute(candidates, [], []);
        }

        var records = new List<PlaybackRecord>();
        foreach (var user in users)
        {
            foreach (var (itemId, userData) in _userDataManager.GetUserDataBatch(items, user))
            {
                records.Add(ToPlaybackRecord(itemId, userData));
            }
        }

        var seriesIds = candidates
            .Where(candidate => candidate.Kind == CategoryItemKind.Series)
            .Select(candidate => candidate.Id)
            .ToHashSet();

        var episodeRollups = new List<EpisodeRollup>();
        if (seriesIds.Count > 0)
        {
            var episodes = _libraryManager.GetItemList(new InternalItemsQuery
            {
                Recursive = true,
                IncludeItemTypes = [BaseItemKind.Episode],
                IsVirtualItem = false
            }).OfType<Episode>().Where(episode => seriesIds.Contains(episode.SeriesId)).ToList();

            if (episodes.Count > 0)
            {
                foreach (var episode in episodes)
                {
                    episodeRollups.Add(new EpisodeRollup(episode.Id, episode.SeriesId));
                }

                foreach (var user in users)
                {
                    foreach (var (episodeId, userData) in _userDataManager.GetUserDataBatch(episodes, user))
                    {
                        records.Add(ToPlaybackRecord(episodeId, userData));
                    }
                }
            }
        }

        return WatchedPolicy.Compute(candidates, episodeRollups, records);
    }

    private static PlaybackRecord ToPlaybackRecord(Guid itemId, UserItemData userData) => new(
        itemId,
        userData.Played,
        userData.PlayCount,
        userData.PlaybackPositionTicks,
        userData.LastPlayedDate);

    /// <summary>
    /// Computes the cast/crew person names credited to each item in one batched query.
    /// An empty person-type list means all credited persons (cast and crew). Items with
    /// no credits are absent from the result.
    /// </summary>
    private IReadOnlyDictionary<Guid, IReadOnlyList<string>> ComputePersonNames(IReadOnlyList<BaseItem> items)
    {
        if (items.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<string>>();
        }

        return _libraryManager.GetPeopleNamesByItems(items.Select(item => item.Id).ToList(), []);
    }
}
