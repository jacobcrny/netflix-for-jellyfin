using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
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
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Playlists;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NetflixCategories.ScheduledTasks;

/// <summary>
/// Scheduled task that builds Netflix-like Jellyfin collections and per-user
/// Recommendation Playlists. Thin adapter: queries the library, maps items to
/// engine snapshots, delegates selection to the <see cref="CategoryEngine"/>,
/// the <see cref="RecommendationPlanner"/>, and the
/// <see cref="PlaylistReconciliationPlanner"/>, runs the legacy migration
/// (<see cref="ManagedCollectionPlanner.PlanLegacyMigration"/>: registered
/// Seed-sourced household Recommendation Collections are deleted and their
/// registry entries dropped), and applies the planners' lifecycle plans
/// through the Jellyfin APIs. The plans carry the lifecycle decisions — sync,
/// freeze, the playlist reconciliation outcomes, and the migration deletions —
/// so the adapter executes them and decides nothing.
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

    public string Description => "Creates and synchronizes Netflix-like collections for movies and shows, and reconciles each user's private Recommendation Playlists.";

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
        // to active (non-disabled) users — playlists are private to their owner,
        // and disabled users receive none. The RecommendationPlanner returns an
        // empty plan when the feature is off.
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
        var playlistPlans = RecommendationPlanner.Plan(
            snapshots,
            userStates,
            new RecommendationSettings(recommendationsEnabled, configuration.RecommendationSeedCount, configuration.RecommendationLookbackDays),
            userDisplayNames,
            now,
            _logger);
        _logger.LogInformation("Planning {Count} Recommendation Playlists", playlistPlans.Count);

        // Playlist reconciliation is planned BEFORE the collection plans are
        // applied: the collection phase never touches registry.Playlists (the
        // registry's With/Without helpers preserve it), so planning against the
        // pre-application registry is safe. When the feature is off, reconciliation
        // is skipped entirely — planning against the empty plan would Delete every
        // registered playlist, and toggling the feature off must leave existing
        // playlists untouched.
        IReadOnlyList<PlaylistReconciliationPlan> playlistActions = recommendationsEnabled
            ? PlaylistReconciliationPlanner.Plan(registry, playlistPlans, EnumerateOwnedPlaylistSnapshots(registry, playlistPlans, users))
            : [];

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

        // One progress accounting across all phases: every applied action —
        // migration deletion, collection, or playlist — advances the run by
        // one step.
        var totalSteps = plan.Count + legacyDeletions.Count + playlistActions.Count;
        var completedSteps = 0;
        foreach (var deletion in legacyDeletions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            registry = ApplyLegacyDeletion(deletion, context, registry);
            progress.Report(++completedSteps / (double)totalSteps * 100D);
        }

        for (var index = 0; index < plan.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            registry = await ApplyPlanAsync(plan[index], context, registry, cancellationToken).ConfigureAwait(false);
            progress.Report(++completedSteps / (double)totalSteps * 100D);
        }

        foreach (var action in playlistActions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            registry = await ApplyPlaylistActionAsync(action, registry).ConfigureAwait(false);

            // A created playlist is registered and saved the moment it exists:
            // from this point the playlist is a real artifact, and losing its
            // registration to a crash later in the run would leave an owned
            // playlist outside the registry — never reconciled or deleted
            // again. Every other registration change waits for the final save.
            if (action.Outcome == PlaylistReconciliationOutcome.Create)
            {
                SaveRegistry(registryPath, registry);
            }

            progress.Report(++completedSteps / (double)totalSteps * 100D);
        }

        registry = PruneStaleRegistryEntries(registry, context);

        // Saved once more at the end of the run, atomically. Creations were
        // already persisted per playlist above; this final save covers the
        // remaining registration changes. A crash mid-run loses those, and the
        // next run re-migrates idempotently.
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
    /// updated registry: deletes the registered household Recommendation
    /// Collection — ungated, unlike Orphaned Collection cleanup, which the
    /// EnableOrphanCleanup toggle gates (ADR 0002: the migration replaces the
    /// household artifacts, it is not cleanup) — and drops its registry entry.
    /// The plan carries the migration decision; this adapter executes it and
    /// re-derives nothing.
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
            _logger.LogInformation("Deleted legacy household Recommendation Collection {CollectionName} ({CollectionId}): replaced by per-user Recommendation Playlists", collection.Name, deletion.CollectionId);
        }
        else
        {
            _logger.LogInformation("Legacy household Recommendation Collection {CollectionName} ({CollectionId}) no longer exists; dropped its stale registry entry", deletion.Source.CollectionName, deletion.CollectionId);
        }

        return registry.Without(deletion.CollectionId);
    }

    /// <summary>
    /// Applies one planned reconciliation action and returns the updated
    /// registry: create registers the new playlist under its (user, seed) key
    /// with its artifact id, update replaces the playlist's name and members
    /// wholesale, delete removes the playlist and drops its registry entry, and
    /// keep re-records nothing. The plans carry the lifecycle decisions; this
    /// adapter executes them and re-derives nothing.
    /// </summary>
    private Task<ProvenanceRegistry> ApplyPlaylistActionAsync(
        PlaylistReconciliationPlan action,
        ProvenanceRegistry registry)
    {
        // Exhaustive switch expression over every PlaylistReconciliationOutcome —
        // the only C# construct the compiler checks for exhaustiveness. A sixth
        // outcome breaks the build (CS8509) instead of silently falling into the
        // destructive Delete arm, and an out-of-range outcome throws
        // SwitchExpressionException at runtime instead of deleting anything.
        // CS8524 (unnamed enum values) is suppressed for the same reason as the
        // collection switch: the planner only ever produces named outcomes.
#pragma warning disable CS8524
        return action.Outcome switch
        {
            PlaylistReconciliationOutcome.Create => ApplyPlaylistCreateAsync(action, registry),
            PlaylistReconciliationOutcome.Update => ApplyPlaylistUpdateAsync(action, registry),
            PlaylistReconciliationOutcome.Delete => Task.FromResult(ApplyPlaylistDelete(action, registry)),
            PlaylistReconciliationOutcome.Keep => Task.FromResult(registry),
        };
#pragma warning restore CS8524
    }

    /// <summary>
    /// Create: creates a fresh private Recommendation Playlist for its owner and
    /// registers it under the plan's (user, seed) key with its artifact id. The
    /// playlist is private by default — <see langword="false"/> for
    /// <c>Public</c> — and the media type is inferred from the members (movies
    /// and series); every plan carries at least one member, so inference always
    /// resolves.
    /// </summary>
    private async Task<ProvenanceRegistry> ApplyPlaylistCreateAsync(
        PlaylistReconciliationPlan action,
        ProvenanceRegistry registry)
    {
        var result = await _playlistManager.CreatePlaylist(new PlaylistCreationRequest
        {
            Name = action.PlaylistName,
            UserId = action.UserId,
            ItemIdList = action.MemberIds,
            Public = false,
        }).ConfigureAwait(false);

        // CreatePlaylist returns the new id in "N" format; the registry stores
        // the Guid. An unparseable id would mean registering an artifact the
        // plugin can never point at again, so the run aborts here — Jellyfin's
        // task runner surfaces the exception — rather than record a wrong
        // ownership link.
        if (!Guid.TryParse(result.Id, out var playlistId))
        {
            _logger.LogError("CreatePlaylist returned an unparseable playlist id \"{PlaylistId}\"; aborting the run so ownership is never recorded wrong", result.Id);
            throw new InvalidOperationException($"CreatePlaylist returned an unparseable playlist id \"{result.Id}\" for Recommendation Playlist \"{action.PlaylistName}\".");
        }

        _logger.LogInformation("Created Recommendation Playlist {PlaylistName} for user {UserId} with {ItemCount} items", action.PlaylistName, action.UserId, action.MemberIds.Count);

        return registry.WithPlaylist(
            new PlaylistKey(action.UserId, action.SeedId),
            action.Source with { PlaylistId = playlistId });
    }

    /// <summary>
    /// Update: replaces the playlist's name and members wholesale with the
    /// plan's — the full-replacement primitive — so hand-edits to an owned
    /// playlist are corrected. Ownership is unchanged: the registry entry
    /// already records the (user, seed) key and artifact id.
    /// </summary>
    private async Task<ProvenanceRegistry> ApplyPlaylistUpdateAsync(
        PlaylistReconciliationPlan action,
        ProvenanceRegistry registry)
    {
        if (action.PlaylistId is not { } playlistId)
        {
            // Defensive: an Update plan always carries the artifact id.
            return registry;
        }

        // Guard first: UpdatePlaylist dereferences the playlist with no null
        // check, so it throws when the playlist is gone or not visible to the
        // user. A playlist that vanished since the run's enumeration is
        // recreated fresh — the same state the planner's "registered artifact
        // no longer exists" branch produces.
        var playlist = _playlistManager.GetPlaylistForUser(playlistId, action.UserId);
        if (playlist is null)
        {
            _logger.LogInformation("Recommendation Playlist {PlaylistName} ({PlaylistId}) no longer exists; recreating it for user {UserId}", action.PlaylistName, playlistId, action.UserId);
            return await ApplyPlaylistCreateAsync(action, registry).ConfigureAwait(false);
        }

        // Non-null Ids replace the member set wholesale; the name is applied
        // in the same call.
        await _playlistManager.UpdatePlaylist(new PlaylistUpdateRequest
        {
            Id = playlistId,
            UserId = action.UserId,
            Name = action.PlaylistName,
            Ids = action.MemberIds,
        }).ConfigureAwait(false);
        _logger.LogInformation("Updated Recommendation Playlist {PlaylistName} for user {UserId}: {ItemCount} items", action.PlaylistName, action.UserId, action.MemberIds.Count);

        return registry;
    }

    /// <summary>
    /// Delete: removes the playlist immediately — full reconciliation, no
    /// freeze and no orphan-cleanup gating — and drops its registry entry.
    /// Ownership is proven by the registry, so no permission check is needed:
    /// the plugin only ever deletes what it created. The deletion follows the
    /// server's own pattern (<c>PlaylistManager.RemovePlaylistsAsync</c>),
    /// keeping the on-disk marker directory.
    /// </summary>
    private ProvenanceRegistry ApplyPlaylistDelete(
        PlaylistReconciliationPlan action,
        ProvenanceRegistry registry)
    {
        var key = new PlaylistKey(action.UserId, action.SeedId);

        if (action.PlaylistId is not { } playlistId)
        {
            // The registry entry carried no artifact id: nothing to delete, the
            // stale entry is pruned.
            _logger.LogInformation("Dropped stale registry entry for user {UserId}'s Recommendation Playlist (no playlist artifact recorded)", action.UserId);
            return registry.WithoutPlaylist(key);
        }

        // Re-verify the artifact still exists and is visible to its owner: it
        // may have been hand-deleted since the run's enumeration, or the user
        // deleted — Jellyfin cascades a deleted user's private playlists with
        // the account. Either way the registry entry is dropped.
        var playlist = _playlistManager.GetPlaylistForUser(playlistId, action.UserId);
        if (playlist is not null)
        {
            _libraryManager.DeleteItem(
                playlist,
                new DeleteOptions { DeleteFileLocation = false, DeleteFromExternalProvider = false },
                playlist.GetParent(),
                false);
            _logger.LogInformation("Deleted Recommendation Playlist {PlaylistName} ({PlaylistId}) for user {UserId}", action.PlaylistName, playlistId, action.UserId);
        }
        else
        {
            _logger.LogInformation("Recommendation Playlist {PlaylistName} ({PlaylistId}) no longer exists; dropped its stale registry entry", action.PlaylistName, playlistId);
        }

        return registry.WithoutPlaylist(key);
    }

    /// <summary>
    /// Projects the registry's playlist entries onto the playlists that exist —
    /// the reconciliation planner's ownership snapshot. Every user the registry
    /// owns a playlist for, or the plan names, has their owned playlists
    /// enumerated once: <c>GetPlaylists</c> is a full library scan, so the
    /// results are cached by artifact id and filtered to
    /// <c>OwnerUserId == user.Id</c> (owned-only). Deleted users are never
    /// enumerated — their playlists went with the account via Jellyfin's own
    /// cascade, so their registry entries surface as Delete actions whose
    /// artifact is already gone.
    /// </summary>
    private List<OwnedPlaylistSnapshot> EnumerateOwnedPlaylistSnapshots(
        ProvenanceRegistry registry,
        IReadOnlyList<RecommendationCollectionPlan> playlistPlans,
        IReadOnlyList<User> users)
    {
        var relevantUserIds = playlistPlans
            .Select(plan => plan.UserId)
            .Concat(registry.Playlists.Keys.Select(key => key.UserId))
            .ToHashSet();

        var ownedById = new Dictionary<Guid, Playlist>();
        foreach (var user in users)
        {
            if (!relevantUserIds.Contains(user.Id))
            {
                continue;
            }

            foreach (var playlist in _playlistManager.GetPlaylists(user.Id))
            {
                if (playlist.OwnerUserId == user.Id)
                {
                    ownedById[playlist.Id] = playlist;
                }
            }
        }

        var snapshots = new List<OwnedPlaylistSnapshot>();
        foreach (var (key, source) in registry.Playlists)
        {
            if (source.PlaylistId is { } playlistId && ownedById.TryGetValue(playlistId, out var playlist))
            {
                // The member order is the playlist's real order, not an
                // enumeration artifact: Jellyfin persists linked children with
                // an explicit sort order — the array order on write, ordered
                // on read — so the reconciliation planner's order-sensitive
                // comparison sees the order the playlist actually has.
                snapshots.Add(new OwnedPlaylistSnapshot(
                    playlistId,
                    playlist.Name,
                    playlist.GetLinkedChildren().Select(child => child.Id).ToList(),
                    key.UserId,
                    key.SeedId));
            }
        }

        return snapshots;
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
