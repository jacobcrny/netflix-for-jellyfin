# Replace household Recommendation Collections with per-user Recommendation Playlists

Date: 2026-12-21

## Status

Accepted. Decided with the maintainer in a design review on 2026-12-21; the settled terms live in `GLOSSARY.md` (**User-Watched**, **Seed**, **Recommendation Playlist**, **Qualifying Result**).

## Context

Recommendation Collections were household-wide: **Seeds** came from any-user **Watched** state, each Seed produced one BoxSet visible to everyone, and the lifecycle was keep/freeze with orphan-cleanup gating. The maintainer asked for recommendations grounded in each user's *own* watch history, for certain users.

Two Jellyfin 12.4 facts shaped the options:

- BoxSets can carry per-user visibility ("shares") in serialized item data, but the share write path is new and has known server-side failures (jellyfin#18534).
- Playlists are first-class, user-scoped items (`BaseItemKind.Playlist`) that plugins create in-process — the ListenBrainz plugin is the working precedent — and Jellyfin filters playlist visibility per user at query time.

## Decision

Recommendations become per-user and are delivered as private Jellyfin playlists, **replacing** the household-wide Recommendation Collections entirely:

1. **Targeting**: every active user with playback history gets personalized recommendations — no allowlist, no opt-in, no minimum activity threshold. A user whose history grounds no **Seed** gets no playlist (ADR 0001's "no empty artifacts" spirit carries over).
2. **Artifact**: one **Recommendation Playlist** per **Seed** per user, named "Because You Watched {Title}" with no username prefix — the playlist is already private to its owner. `SeedCount` and `LookbackDays` stay global settings; the `EnableRecommendationCollections` toggle now gates this feature.
3. **Watch semantics**: new term **User-Watched** — per-user playback state under the same counts-as-played rule (partial playback counts), with the episode→series rollup per user. A recommendation for user U excludes only items U has User-Watched; items only others watched stay eligible. The any-user **Watched** term survives: Categories' `UnwatchedOnly` rule still uses it.
4. **Eligibility**: similarity scoring is unchanged (3 points per shared genre + 2 per shared person, score > 0, shared member cap). The 7.0 community-rating bar and its waiver are evaluated **per user**: waived for U's run when nothing in U's unwatched pool reaches 7.0. U's Seeds rank by the Qualifying-Result count they ground for U; a Seed grounding none is dropped.
5. **Lifecycle**: full reconciliation each run — for every user the plugin creates, updates (name + members), and **deletes** the playlists it owns to match the current plan exactly. No freeze, no orphan-cleanup-toggle gating: a playlist whose Seed aged out is deleted immediately. Feature off → existing playlists untouched. Ownership is recorded in the **Provenance Registry**, extended with playlist entries (user id + seed id); hand-made playlists are never touched, and hand-edits to owned playlists are overwritten each run.
6. **Migration**: the first run of the new version deletes every registered Seed-sourced Recommendation Collection — the registry proves ownership, and each deletion is logged. A lost or corrupt registry leaves old household collections untouched forever: the registry stays the only ownership mechanism.

### Considered Options

- **Per-user BoxSets via Jellyfin "shares"** instead of playlists: rejected. The share write path is new and buggy server-side (#18534), the BoxSet lifecycle (freeze, orphan toggle, poster chain) is machinery a private artifact derived from one user's history does not need, and per-user visibility would have to be maintained by the plugin instead of coming natively with the artifact.
- **Coexistence** (personalized playlists as an additional layer beside household collections): rejected. Two parallel systems under one name, and the household "Because You Watched" collections duplicate what every user now gets privately.
- **Migration via the orphan-cleanup toggle** (reclassify Seed collections as Orphaned Collections): rejected. Installs with cleanup off would keep stale duplicates, contradicting the replacement.
- **Keep/freeze lifecycle for playlists**: rejected. A personal playlist is a pure function of the user's recent history; a frozen "Because You Watched X" from two months ago is stale noise in a private list.

## Consequences

### Positive

- Recommendations reflect each user's own taste; one user's playback can never change another user's recommendations (the per-user rating-bar waiver closes the last household-wide coupling).
- Privacy by construction: playlists are user-scoped and private; no visibility mechanism to maintain.
- The planner's scoring and qualification machinery is reused unchanged, now parameterized per user.

### Negative / accepted costs

- Playlists do not run the TMDB/Fanart poster chain — they carry Jellyfin's default look. That chain existed only for Seed-sourced collections and is removed entirely with them; the Category tile materializer is unaffected.
- Household "Because You Watched" collections disappear on upgrade (auto-deleted); an install that valued them must rebuild equivalents as Categories.
- Hand-edits to plugin-owned playlists do not stick; membership and name are reconciled every run.
- Any-user **Watched** now has exactly one consumer (`UnwatchedOnly`); the two watch semantics must not be conflated in future work.

### Behavior changes recorded here

- The settings page keeps its three setting names and defaults (toggle, seed count 5, lookback 30 days); only their meaning and wording change.
- The Provenance Registry file gains playlist entries; the schema version stays 1 — the change is additive, old files load as-is, and `Seed` entries stay parseable so the migration can find and delete them.