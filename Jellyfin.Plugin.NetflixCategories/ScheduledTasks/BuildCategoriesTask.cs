using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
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
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.ScheduledTasks;

/// <summary>
/// Scheduled task that builds Netflix-like Jellyfin collections and per-user
/// Recommendation Collections. Thin adapter: queries the library, maps items to
/// engine snapshots, delegates selection to the <see cref="CategoryEngine"/>
/// and the <see cref="RecommendationPlanner"/>, runs the migrations and the
/// cleanup (<see cref="ManagedCollectionPlanner.PlanLegacyMigration"/>:
/// registered user-less Seed-sourced household Recommendation Collections are
/// deleted and their registry entries dropped;
/// <see cref="SupersededArtifactPlanner.PlanPlaylistMigration"/>: the
/// playlist-era Recommendation Playlists are deleted as superseded artifacts;
/// <see cref="SupersededArtifactPlanner.PlanCollectionCleanup"/>: the
/// out-of-plan Recommendation Collections are deleted), and applies the plans
/// through the Jellyfin APIs. The plans carry the lifecycle decisions — sync,
/// freeze, and the deletions — so the adapter executes them and decides
/// nothing. Recommendation Collections are household-visible BoxSets: each
/// plan is reconciled against the registry and the BoxSets that exist — kept
/// and synchronized, renamed on drift, or created fresh and registered under
/// the new BoxSet's id.
/// </summary>
public class BuildCategoriesTask : IScheduledTask
{
    private readonly IApplicationPaths _applicationPaths;
    private readonly ICollectionManager _collectionManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IPlaylistManager _playlistManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly ILogger<BuildCategoriesTask> _logger;
    private readonly PosterMaterializer _posterMaterializer;

    /// <remarks>
    /// <see cref="PosterMaterializer"/> is deliberately constructed here rather
    /// than injected: it is an internal, container-unregistered helper, and its
    /// input — <c>IItemPersistenceService</c> — is itself constructor-injected
    /// above, so the dependency is visible to the reader without adding
    /// container registrations for an internal module.
    /// </remarks>
    public BuildCategoriesTask(
        IItemPersistenceService itemPersistenceService,
        IApplicationPaths applicationPaths,
        ICollectionManager collectionManager,
        ILibraryManager libraryManager,
        IPlaylistManager playlistManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        ILogger<BuildCategoriesTask> logger)
    {
        _applicationPaths = applicationPaths;
        _collectionManager = collectionManager;
        _libraryManager = libraryManager;
        _playlistManager = playlistManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _logger = logger;
        _posterMaterializer = new PosterMaterializer(itemPersistenceService);
    }

    public string Name => "Build Netflix Categories";

    public string Category => "Netflix Categories";

    public string Description => "Creates and synchronizes Netflix-like collections for movies and shows, and reconciles each user's Recommendation Collections.";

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

        // Playback records are fetched once per run, per user, for every user —
        // including disabled ones: the any-user Watched state (the Categories'
        // UnwatchedOnly rule) spans the whole household, while per-user
        // planning is filtered to active users below.
        var users = _userManager.GetUsers().ToList();
        var playback = FetchPlaybackFacts(libraryItems, users);
        var watchState = WatchedPolicy.Compute(
            playback.Candidates,
            playback.EpisodeRollups,
            playback.RecordsByUser.Values.SelectMany(records => records));
        var personNamesByItem = ComputePersonNames(libraryItems);
        var snapshots = ToSnapshots(libraryItems, watchState, personNamesByItem, _logger);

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
        _logger.LogInformation("Provenance registry holds {CollectionCount} registered collections and {PlaylistCount} registered playlists", registry.Entries.Count, registry.Playlists.Count);

        var recommendationsEnabled = configuration.EnableRecommendationCollections;

        // Per-user Recommendation Collection planning (ticket #39): the per-user
        // User-Watched state is computed from every user's records, then filtered
        // to active (non-disabled) users — disabled users receive none. The
        // RecommendationPlanner returns an empty plan when the feature is off.
        var activeUserIds = users
            .Where(user => !user.HasPermission(PermissionKind.IsDisabled))
            .Select(user => user.Id)
            .ToHashSet();
        var userStates = WatchedPolicy.ComputePerUser(playback.Candidates, playback.EpisodeRollups, playback.RecordsByUser)
            .Where(state => activeUserIds.Contains(state.UserId))
            .ToList();
        // The planner composes the plan names itself from a plain user-id →
        // display-name map (issue #48): the task-side projection from the user
        // manager is the only Jellyfin surface the name rule touches, keeping
        // the planner free of Jellyfin types. Jellyfin 12.x carries no separate
        // display name on the user entity — the name shown in visual login and
        // UserDto.Name is the Username — so that is the display name here.
        var userDisplayNames = users.ToDictionary(user => user.Id, user => user.Username);
        var collectionPlans = RecommendationPlanner.Plan(
            snapshots,
            userStates,
            new RecommendationSettings(recommendationsEnabled, configuration.RecommendationSeedCount, configuration.RecommendationLookbackDays),
            userDisplayNames,
            now,
            _logger);
        _logger.LogInformation("Planning {Count} Recommendation Collections", collectionPlans.Count);

        var context = new BuildContext(snapshots, boxesetsById, configuration, now);
        var categorySnapshots = categories
            .Where(category => !string.IsNullOrWhiteSpace(category.Name))
            .Select(category => new CategorySnapshot(category.Name, category.Enabled, CategoryRuleTranslation.Translate(category)))
            .ToList();
        var collectionSnapshots = existingBoxesets
            .Select(boxset => new CollectionSnapshot(boxset.Id, boxset.Name))
            .ToList();
        var plan = ManagedCollectionPlanner.Plan(registry, categorySnapshots, collectionSnapshots);

        // Legacy migration (ticket #40, ADR 0002): planned against the same
        // pre-application registry as the plans above, so the migration's
        // removals can never reopen this run's first-run window — a registry
        // left holding only Seed entries would otherwise look empty to the
        // planner. Runs every run, ungated by version and by the
        // orphan-cleanup toggle; idempotent.
        var legacyDeletions = ManagedCollectionPlanner.PlanLegacyMigration(registry);

        // Playlist-era migration (ticket #50, ADR 0004): every registered
        // playlist is superseded by Recommendation Collections and deleted —
        // the registry entry is the only ownership proof, so hand-made
        // playlists are invisible. Planned against the same pre-application
        // registry as everything above; ungated like the legacy migration —
        // a superseded artifact is superseded regardless of the toggle.
        var playlistMigrations = SupersededArtifactPlanner.PlanPlaylistMigration(registry);

        // Out-of-plan cleanup (ticket #50): the registered user-owned
        // Recommendation Collections whose (user, seed) fell out of the
        // current plan — genre-deduplication losers and gone Seeds — are
        // deleted. Gated by the recommendations toggle like the planner:
        // with recommendations off the plan is empty, and an ungated cleanup
        // would delete every registered collection.
        IReadOnlyList<RecommendationCleanupDeletion> recommendationCleanups = recommendationsEnabled
            ? SupersededArtifactPlanner.PlanCollectionCleanup(registry, collectionPlans)
            : [];

        // One progress accounting across all phases: every applied action —
        // migration or cleanup deletion, Managed Collection, or Recommendation
        // Collection — advances the run by one step.
        var totalSteps = plan.Count + legacyDeletions.Count + playlistMigrations.Count + collectionPlans.Count + recommendationCleanups.Count;
        var completedSteps = 0;
        foreach (var deletion in legacyDeletions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            registry = ApplyLegacyDeletion(deletion, context, registry);
            progress.Report(++completedSteps / (double)totalSteps * 100D);
        }

        foreach (var migration in playlistMigrations)
        {
            cancellationToken.ThrowIfCancellationRequested();

            registry = ApplyPlaylistMigrationDeletion(migration, registry);
            progress.Report(++completedSteps / (double)totalSteps * 100D);
        }

        for (var index = 0; index < plan.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            registry = await ApplyPlanAsync(plan[index], context, registry, cancellationToken).ConfigureAwait(false);
            progress.Report(++completedSteps / (double)totalSteps * 100D);
        }

        foreach (var collectionPlan in collectionPlans)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (updatedRegistry, created) = await ApplyRecommendationPlanAsync(collectionPlan, context, registry, cancellationToken).ConfigureAwait(false);
            registry = updatedRegistry;

            // A created Recommendation Collection is registered and saved the
            // moment it exists: from this point the BoxSet is a real artifact,
            // and losing its registration to a crash later in the run would
            // leave an owned BoxSet outside the registry — never reconciled or
            // deleted again. Every other registration change waits for the
            // final save.
            if (created)
            {
                SaveRegistry(registryPath, registry);
            }

            progress.Report(++completedSteps / (double)totalSteps * 100D);
        }

        foreach (var cleanup in recommendationCleanups)
        {
            cancellationToken.ThrowIfCancellationRequested();

            registry = ApplyRecommendationCleanupDeletion(cleanup, context, registry);
            progress.Report(++completedSteps / (double)totalSteps * 100D);
        }

        registry = PruneStaleRegistryEntries(registry, context);

        // Saved once more at the end of the run, atomically. Creations were
        // already persisted per Recommendation Collection above; this final
        // save covers the remaining registration changes. A crash mid-run
        // loses those, and the next run re-migrates idempotently.
        SaveRegistry(registryPath, registry);

        progress.Report(100D);
        _logger.LogInformation("Finished building Netflix Categories collections");
    }

    /// <summary>
    /// Saves the provenance registry atomically. A save failure is logged, not
    /// thrown: the registry is recoverable state, and the next run re-migrates
    /// from the library.
    /// </summary>
    private void SaveRegistry(string registryPath, ProvenanceRegistry registry)
    {
        try
        {
            ProvenanceRegistryFile.Save(registryPath, registry);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save the provenance registry; the next run will re-migrate from the library");
        }
    }

    /// <summary>
    /// Per-run state shared while applying the lifecycle plan: the library
    /// snapshot, the collections by id, the configuration, and the run's single
    /// pinned reference time — every membership computation in the run reads
    /// <see cref="Now"/>, so one run shares one "now" (issue #26).
    /// </summary>
    private sealed record BuildContext(
        List<ItemSnapshot> Snapshots,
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
    /// membership and registers it. Only Category sources reach here: the
    /// planner is Categories-only (ticket #39), so every Create plan carries a
    /// Category source and its stamped rule.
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
        await EnsureTileImageAsync(collection, CategoryImages.GetKeyForCategory(managed.Source.Name), cancellationToken).ConfigureAwait(false);

        return registry.With(collection.Id, managed.Source);
    }

    /// <summary>
    /// Keep: re-records the registration. The plan states what the keep means —
    /// the adapter executes, it does not re-derive: a Sync plan aligns
    /// membership with the source's current state; a Freeze plan (a Disabled
    /// Category's collection) is never synchronized.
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
            // A Disabled Category is frozen: its Managed Collection is neither
            // synchronized nor touched in any way.
            _logger.LogDebug("Skipping Disabled Category {CategoryName}", managed.Source.Name);
            return registry;
        }

        var memberIds = ResolveMemberIds(managed, context);
        await SynchronizeCollectionAsync(collection, memberIds, context.Configuration.RemoveItemsThatNoLongerMatch).ConfigureAwait(false);
        await EnsureTileImageAsync(collection, CategoryImages.GetKeyForCategory(managed.Source.Name), cancellationToken).ConfigureAwait(false);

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
        // Orphaned Collection: its Category was removed from configuration.
        // Execution is gated by the global EnableOrphanCleanup toggle (default
        // on); when it is off, nothing is deleted and the collection is kept for
        // inspection.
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

        // Re-verify the collection still exists before deleting: it may have
        // been hand-deleted since the run's library snapshot. Either way the
        // registry entry is dropped — a delete for a collection that is
        // already gone simply removes the stale entry.
        if (context.BoxesetsById.TryGetValue(collectionId, out var orphan))
        {
            _libraryManager.DeleteItem(orphan, new DeleteOptions());
            _logger.LogInformation("Deleted Orphaned Collection {CollectionName} ({CollectionId}): its Category was removed from configuration", orphan.Name, collectionId);
        }
        else
        {
            _logger.LogInformation("Orphaned Collection {CollectionName} ({CollectionId}) no longer exists; dropped its stale registry entry (its Category was removed from configuration)", managed.CollectionName, collectionId);
        }

        return registry.Without(collectionId);
    }

    /// <summary>
    /// Applies one legacy-migration deletion (ticket #40) and returns the
    /// updated registry: deletes the registered user-less Seed-sourced
    /// household Recommendation Collection — ungated, unlike Orphaned
    /// Collection cleanup, which the EnableOrphanCleanup toggle gates (ADR
    /// 0002: the migration replaces the household artifacts, it is not
    /// cleanup) — and drops its registry entry. The plan carries the
    /// migration decision; this adapter executes it and re-derives nothing.
    /// </summary>
    private ProvenanceRegistry ApplyLegacyDeletion(
        LegacyCollectionDeletion deletion,
        BuildContext context,
        ProvenanceRegistry registry)
    {
        // Re-verify the collection still exists before deleting: it may have
        // been hand-deleted since the run's library snapshot. Either way the
        // registry entry is dropped — a migration for a collection that is
        // already gone simply removes the stale entry.
        if (context.BoxesetsById.TryGetValue(deletion.CollectionId, out var collection))
        {
            _libraryManager.DeleteItem(collection, new DeleteOptions());
            _logger.LogInformation("Deleted legacy household Recommendation Collection {CollectionName} ({CollectionId}): replaced by per-user Recommendation Collections", collection.Name, deletion.CollectionId);
        }
        else
        {
            _logger.LogInformation("Legacy household Recommendation Collection {CollectionName} ({CollectionId}) no longer exists; dropped its stale registry entry", deletion.Source.CollectionName, deletion.CollectionId);
        }

        return registry.Without(deletion.CollectionId);
    }

    /// <summary>
    /// Applies one playlist-era migration deletion (ticket #50, ADR 0004) and
    /// returns the updated registry: deletes the registered Recommendation
    /// Playlist and drops its registry entry. The registry is the only
    /// ownership proof, so a hand-made playlist — whatever its name — is
    /// invisible and never touched. An entry recorded before artifact ids
    /// existed carries a null playlist id: there is no artifact to delete, so
    /// the entry is dropped only, never name-matched. A playlist that vanished
    /// since the run's enumeration — hand-deleted, or a deleted user's private
    /// playlists cascaded with the account — simply drops the stale entry.
    /// </summary>
    private ProvenanceRegistry ApplyPlaylistMigrationDeletion(
        PlaylistMigrationDeletion deletion,
        ProvenanceRegistry registry)
    {
        if (deletion.PlaylistId is { } playlistId)
        {
            var playlist = _playlistManager.GetPlaylistForUser(playlistId, deletion.Key.UserId);
            if (playlist is not null)
            {
                _libraryManager.DeleteItem(
                    playlist,
                    new DeleteOptions { DeleteFileLocation = false, DeleteFromExternalProvider = false },
                    playlist.GetParent(),
                    false);
                _logger.LogInformation("Deleted Recommendation Playlist {PlaylistName} ({PlaylistId}) for user {UserId}: replaced by Recommendation Collections", deletion.Source.CollectionName, playlistId, deletion.Key.UserId);
            }
            else
            {
                _logger.LogInformation("Recommendation Playlist {PlaylistName} ({PlaylistId}) no longer exists; dropped its stale registry entry", deletion.Source.CollectionName, playlistId);
            }
        }
        else
        {
            _logger.LogInformation("Recommendation Playlist {PlaylistName} was recorded without an artifact id; dropped its registry entry", deletion.Source.CollectionName);
        }

        return registry.WithoutPlaylist(deletion.Key);
    }

    /// <summary>
    /// Applies one out-of-plan Recommendation Collection cleanup (ticket #50)
    /// and returns the updated registry: deletes the registered user-owned
    /// Recommendation Collection whose (user, seed) fell out of the current
    /// plan — a genre-deduplication loser or a gone Seed, with no frozen-gone
    /// semantics — and drops its registry entry. The registry is the only
    /// ownership proof, so a hand-made collection is invisible and never
    /// touched. A collection that vanished since the run's snapshot simply
    /// drops the stale entry.
    /// </summary>
    private ProvenanceRegistry ApplyRecommendationCleanupDeletion(
        RecommendationCleanupDeletion deletion,
        BuildContext context,
        ProvenanceRegistry registry)
    {
        if (context.BoxesetsById.TryGetValue(deletion.CollectionId, out var collection))
        {
            _libraryManager.DeleteItem(collection, new DeleteOptions());
            _logger.LogInformation("Deleted Recommendation Collection {CollectionName} ({CollectionId}): fell out of the current recommendation plan", collection.Name, deletion.CollectionId);
        }
        else
        {
            _logger.LogInformation("Recommendation Collection {CollectionName} ({CollectionId}) no longer exists; dropped its stale registry entry", deletion.Source.CollectionName, deletion.CollectionId);
        }

        return registry.Without(deletion.CollectionId);
    }

    /// <summary>
    /// Applies one Recommendation Collection plan and returns the updated
    /// registry together with whether the collection was created: a plan whose
    /// (user, seed) pair is already registered — and whose BoxSet still exists
    /// — is kept: renamed on name drift, its members synchronized (stale
    /// members removed, so the member cap holds), its poster ensured, and its
    /// registration re-recorded; otherwise a fresh household-visible BoxSet is
    /// created, registered under the new BoxSet's id, and the caller saves the
    /// registry immediately so a crash later in the run can never orphan the
    /// artifact. Stale entries (registered, BoxSet gone) fall through to
    /// creation; the end-of-run prune drops them. Playlist-era registry
    /// entries — keyed (user, seed) under <see cref="ProvenanceRegistry.Playlists"/>
    /// — are a different artifact kind and are never touched here: the
    /// playlist-era migration (#50) deletes them.
    /// </summary>
    private async Task<(ProvenanceRegistry Registry, bool Created)> ApplyRecommendationPlanAsync(
        RecommendationCollectionPlan plan,
        BuildContext context,
        ProvenanceRegistry registry,
        CancellationToken cancellationToken)
    {
        var source = new ProvenanceSource(ProvenanceSourceKind.Seed, plan.SeedTitle, plan.SeedId, plan.UserId);

        if (FindRegisteredRecommendationCollection(plan, context, registry) is { } collection)
        {
            if (!string.Equals(collection.Name, plan.CollectionName, StringComparison.Ordinal))
            {
                var previousName = collection.Name;
                collection.Name = plan.CollectionName;
                await collection.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("Renamed Recommendation Collection '{PreviousName}' to '{CollectionName}'", previousName, plan.CollectionName);
            }

            // Set-based and unconditional: BoxSet read order is not guaranteed,
            // so an order-sensitive comparison would churn forever, and the
            // member cap only holds if stale members are removed.
            await SynchronizeCollectionAsync(collection, plan.MemberIds, removeStale: true).ConfigureAwait(false);
            await EnsureRecommendationPosterAsync(collection, plan, context.Configuration, cancellationToken).ConfigureAwait(false);

            return (registry.With(collection.Id, source), false);
        }

        var created = await _collectionManager.CreateCollectionAsync(new CollectionCreationOptions
        {
            Name = plan.CollectionName,
            IsLocked = true,
            ItemIdList = plan.MemberIds.Select(id => id.ToString("N")).ToArray(),
        }).ConfigureAwait(false);

        // The fresh BoxSet joins the run's snapshot so the end-of-run prune
        // sees its registration as live.
        context.BoxesetsById[created.Id] = created;
        _logger.LogInformation("Created Recommendation Collection {CollectionName} for user {UserId} with {ItemCount} items", plan.CollectionName, plan.UserId, plan.MemberIds.Count);
        await EnsureRecommendationPosterAsync(created, plan, context.Configuration, cancellationToken).ConfigureAwait(false);

        return (registry.With(created.Id, source), true);
    }

    /// <summary>
    /// Finds the BoxSet the registry proves the plugin owns for a plan's
    /// (user, seed) pair: a user-owned collection entry
    /// (<see cref="ProvenanceArtifactKind.UserOwnedArtifact"/>) carrying the
    /// pair's user id and Seed id — matched explicitly, since the discriminator
    /// only narrows the kind — whose BoxSet still exists in the run's snapshot.
    /// Entries are scanned in collection-id order so repeated runs pick the
    /// same BoxSet when several entries match; a stale entry (registered,
    /// BoxSet gone) yields no match, so the plan falls through to creation and
    /// the end-of-run prune drops the stale entry. Playlist-era entries under
    /// <see cref="ProvenanceRegistry.Playlists"/> are a different artifact
    /// kind and are never returned.
    /// </summary>
    private BoxSet? FindRegisteredRecommendationCollection(
        RecommendationCollectionPlan plan,
        BuildContext context,
        ProvenanceRegistry registry)
    {
        foreach (var (collectionId, source) in registry.Entries.OrderBy(entry => entry.Key))
        {
            if (source.ArtifactKind != ProvenanceArtifactKind.UserOwnedArtifact
                || source.UserId != plan.UserId
                || source.SeedId != plan.SeedId)
            {
                continue;
            }

            if (context.BoxesetsById.TryGetValue(collectionId, out var collection))
            {
                return collection;
            }
        }

        return null;
    }

    /// <summary>
    /// Ensures a Recommendation Collection's poster, trying sources in order
    /// until one resolves:
    /// <list type="number">
    /// <item>the Seed's own Primary image, when it resolves to a local file;</item>
    /// <item>TMDB, gated on the optional <c>TmdbApiKey</c> configuration — an
    /// exact provider-id lookup, else a title+year search;</item>
    /// <item>Fanart.tv, keyed by the installed Fanart plugin's own personal API
    /// key (auto-read, best-effort) — looked up by the Seed's Tvdb id, else its
    /// IMDb id;</item>
    /// <item>the default tile, the last resort.</item>
    /// </list>
    /// Every source materializes into the same <c>seed-{SeedId}.jpg</c> file
    /// through the one poster materialization path (<see cref="PosterMaterializer"/>),
    /// idempotent by content, so steady-state runs do no work and a local Seed
    /// poster that appears later wins over an external one. Run on creation and
    /// on every keep: a Seed that gains a local poster later self-heals on a
    /// subsequent run. The Seed item is read once here and its provider ids are
    /// consumed at write time — no snapshot or registry plumbing — which is
    /// sound because reconciliation deletes a collection whose Seed is gone
    /// rather than freezing it; a gone Seed needs no chain handling beyond
    /// falling through safely to the default tile. API keys and request URLs —
    /// which embed the keys — are never logged.
    /// </summary>
    private async Task EnsureRecommendationPosterAsync(
        BoxSet collection,
        RecommendationCollectionPlan plan,
        PluginConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var seed = _libraryManager.GetItemById(plan.SeedId);
        if (seed is null)
        {
            // The Seed is gone: reconciliation deletes the collection on a
            // later run, so no external lookup is worth its API calls — fall
            // through safely to the default tile.
            _logger.LogDebug("Seed {SeedId} no longer exists in the library", plan.SeedId);
            await EnsureTileImageAsync(collection, CategoryImages.DefaultImageKey, cancellationToken).ConfigureAwait(false);
            return;
        }

        // 1. The Seed's own poster, when it resolves to a local file.
        if (ResolveSeedImage(seed) is { } seedImage)
        {
            await _posterMaterializer.MaterializeAsync(
                collection,
                SeedPosterPath(plan.SeedId),
                File.ReadAllBytes(seedImage.Path),
                seedImage.Width,
                seedImage.Height,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        // Provider ids are read at write time from the Seed's library item —
        // never snapshotted or registered.
        var tmdbProviderId = seed.TryGetProviderId(MetadataProvider.Tmdb, out var tmdbId) ? tmdbId : null;
        var imdbProviderId = seed.TryGetProviderId(MetadataProvider.Imdb, out var imdbId) ? imdbId : null;
        var tvdbProviderId = seed.TryGetProviderId(MetadataProvider.Tvdb, out var tvdbId) ? tvdbId : null;

        // One external source, end to end: log the attempt, fetch the poster,
        // and materialize it when one resolves. True when a poster was applied.
        async Task<bool> TryMaterializeExternalPosterAsync(
            string sourceName,
            Func<Task<byte[]?>> fetchPoster,
            int width,
            int height)
        {
            _logger.LogDebug("Recommendation Collection {CollectionName}: resolving the poster from {Source}", collection.Name, sourceName);
            var poster = await fetchPoster().ConfigureAwait(false);
            if (poster is null)
            {
                _logger.LogDebug("{Source} resolved no poster for Recommendation Collection {CollectionName}", sourceName, collection.Name);
                return false;
            }

            await _posterMaterializer.MaterializeAsync(collection, SeedPosterPath(plan.SeedId), poster, width, height, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Applied the {Source} poster to Recommendation Collection {CollectionName}", sourceName, collection.Name);
            return true;
        }

        // 2. TMDB, gated on the configured key: no key, no calls.
        if (!string.IsNullOrWhiteSpace(configuration.TmdbApiKey)
            && await TryMaterializeExternalPosterAsync(
                "TMDB",
                () => TmdbPosterClient.FindPosterAsync(tmdbProviderId, imdbProviderId, tvdbProviderId, plan.SeedTitle, configuration.TmdbApiKey, cancellationToken),
                TmdbPosterClient.PosterWidth,
                TmdbPosterClient.PosterHeight).ConfigureAwait(false))
        {
            return;
        }

        // 3. Fanart.tv, keyed by the installed Fanart plugin's own personal API
        // key: absent, unreadable, or empty, the source is skipped. The Fanart
        // API response carries no image dimensions; the collection's Primary
        // image is refreshed on the next library scan, so 0x0 is the honest
        // placeholder.
        var fanartKey = FanartPosterClient.ResolvePersonalApiKey(Path.Combine(_applicationPaths.DataPath, "plugins", "configurations"), _logger);
        if (fanartKey is not null
            && await TryMaterializeExternalPosterAsync(
                "Fanart.tv",
                () => FanartPosterClient.FindPosterAsync(tvdbProviderId, imdbProviderId, fanartKey, _logger, cancellationToken),
                0,
                0).ConfigureAwait(false))
        {
            return;
        }

        // 4. Last resort: the default tile, so every collection stays visually
        // present — never broken.
        _logger.LogInformation("Recommendation Collection {CollectionName}: no poster could be resolved (Seed {SeedId}); applying the default tile", collection.Name, plan.SeedId);
        await EnsureTileImageAsync(collection, CategoryImages.DefaultImageKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The on-disk path of a Recommendation Collection's materialized Seed
    /// poster: every poster source writes into the same seed-{SeedId}.jpg file
    /// under the plugin's data directory.
    /// </summary>
    private string SeedPosterPath(Guid seedId)
    {
        return Path.Combine(PluginDataDirectory.Resolve(_applicationPaths), $"seed-{seedId}.jpg");
    }

    /// <summary>
    /// Resolves a Seed's Primary image to a local file that exists on disk: a
    /// remote-only or missing image does not resolve. Null when the poster is
    /// not locally usable.
    /// </summary>
    private ItemImageInfo? ResolveSeedImage(BaseItem seed)
    {
        var imageInfo = seed.GetImageInfo(ImageType.Primary, 0);
        if (imageInfo is not null && !string.IsNullOrWhiteSpace(imageInfo.Path) && File.Exists(imageInfo.Path))
        {
            return imageInfo;
        }

        _logger.LogDebug("Seed {SeedId} has no Primary image usable as a local file ({Path})", seed.Id, imageInfo?.Path ?? "none");
        return null;
    }
    /// <summary>
    /// Resolves the member ids a Managed Collection should hold for its source —
    /// the single place the adapter resolves BoxSet membership: the Category's
    /// current Matches. Called only for plans that direct membership computation
    /// (a Category Create or a sync Keep), where the planner guarantees the
    /// stamped rule.
    /// </summary>
    private IReadOnlyList<Guid> ResolveMemberIds(ManagedCollectionPlan managed, BuildContext context)
    {
        // The planner only emits a membership-computing plan for a Category and
        // stamps the Category's rule onto it, so a rule always resolves here.
        var matches = CategoryEngine.SelectMatches(context.Snapshots, managed.Rule!, context.Configuration.MaxItemsPerCategory, context.Now);
        return matches.Select(item => item.Id).ToList();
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
    /// default tile (the Recommendation Collection fallback) — by routing its
    /// bytes through the one poster materialization path
    /// (<see cref="PosterMaterializer"/>): written to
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
            cancellationToken);
    }

    private static List<ItemSnapshot> ToSnapshots(
        IEnumerable<BaseItem> items,
        WatchedState watchState,
        IReadOnlyDictionary<Guid, IReadOnlyList<string>> personNamesByItem,
        ILogger logger)
    {
        var snapshots = new List<ItemSnapshot>();
        var namelessSkipped = 0;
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
                // Nameless Item guard (issue #42): an item whose name went
                // missing or corrupted — Jellyfin's item-update endpoint can
                // null Name when a metadata request omits it — is excluded
                // from the shared snapshot list before any snapshot is
                // constructed, so it can never become a Match or a
                // Qualifying Result. The shared ItemNameFilter predicate
                // catches all three Nameless Item flavours — null,
                // whitespace-only, and names that empty after trailing
                // provider-ID suffix stripping; the planner's post-clean
                // filter remains as defence in depth. Predicate only:
                // healthy items that merely carry a suffix pass through
                // with their Name unchanged. Playback facts were fetched
                // upstream and stay unaffected. Skips are aggregated into
                // one Debug line below, never logged per item.
                if (ItemNameFilter.IsNameless(item.Name))
                {
                    namelessSkipped++;
                    continue;
                }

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

        if (namelessSkipped > 0)
        {
            logger.LogDebug(
                "Skipped {Count} Nameless Item(s) with no usable name at snapshot ingestion (null, whitespace-only, or suffix-only name): a Nameless Item can never be a Match, a Seed, or a member of a curated artifact.",
                namelessSkipped);
        }

        return snapshots;
    }

    /// <summary>
    /// The playback facts of one run, fetched once and shared by both state
    /// computations: the candidate items, the episode-to-series rollup, and the
    /// per-user playback records — one record list per user, for every user
    /// including disabled ones (the any-user Watched state spans the whole
    /// household; the per-user filtering happens at the planning seam).
    /// </summary>
    private sealed record PlaybackFacts(
        IReadOnlyList<WatchCandidate> Candidates,
        IReadOnlyList<EpisodeRollup> EpisodeRollups,
        IReadOnlyDictionary<Guid, IEnumerable<PlaybackRecord>> RecordsByUser);

    /// <summary>
    /// Fetches the per-user playback records for the candidate items: Jellyfin
    /// 12.4 has no "played by any user" query, so the adapter queries user data
    /// per user — once for the candidate items, once for the episodes of the
    /// candidate series — and groups the records by user. The engine decides
    /// Watched state from these facts; this method only fetches.
    /// </summary>
    private PlaybackFacts FetchPlaybackFacts(IReadOnlyList<BaseItem> items, IReadOnlyList<User> users)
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

        if (users.Count == 0 || items.Count == 0)
        {
            return new PlaybackFacts(candidates, [], new Dictionary<Guid, IEnumerable<PlaybackRecord>>());
        }

        var recordsByUser = new Dictionary<Guid, List<PlaybackRecord>>();
        foreach (var user in users)
        {
            var records = new List<PlaybackRecord>();
            foreach (var (itemId, userData) in _userDataManager.GetUserDataBatch(items, user))
            {
                records.Add(ToPlaybackRecord(itemId, userData));
            }

            recordsByUser[user.Id] = records;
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
                        recordsByUser[user.Id].Add(ToPlaybackRecord(episodeId, userData));
                    }
                }
            }
        }

        return new PlaybackFacts(
            candidates,
            episodeRollups,
            recordsByUser.ToDictionary(entry => entry.Key, entry => (IEnumerable<PlaybackRecord>)entry.Value));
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
