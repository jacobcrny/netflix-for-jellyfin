# Netflix Categories for Jellyfin

A Jellyfin 12.4 plugin that builds and synchronizes Netflix-style Managed Collections — rule-based **Categories** — and grounds household-visible **"Because You Watched"** Recommendation Collections in each user's **User-Watched** history.

## What it does

The scheduled task **Netflix Categories > Build Netflix Categories** (daily by default) builds and syncs two kinds of artifacts:

**Categories** — named rules over your library, each synced into one Managed Collection. The plugin ships with a default catalog of twelve:

- New Releases
- Trending Now
- Popular Movies
- Binge-Worthy Shows
- Action & Adventure
- Comedies
- Dramas
- Sci-Fi & Fantasy
- Horror
- Romance
- Documentaries
- Family & Kids

**Recommendation Collections** — household-visible BoxSets named "{User} — Because You Watched {SeedTitle}", one per genre per user, grounded in what that user recently **User-Watched** (see below).

Everything is configured on the plugin settings page: **Dashboard > Plugins > Netflix Categories**.

## Category rules

A **Match** is a library item that satisfies every rule of its Category:

| Rule | Behavior |
| --- | --- |
| `ItemType` | `Movie`, `Series`, or `Both`. |
| `Genres` / `Tags` | The item matches when it carries any configured value (case-insensitive). |
| `ExcludeGenres` / `ExcludeTags` | An item carrying any excluded genre or tag never matches. |
| `MaxAgeDays` | Maximum age in days, measured from the item's premiere (or creation) date. |
| `MinCommunityRating` | Minimum community rating; items without a rating never match. |
| `YearMin` / `YearMax` | An inclusive release-year window, e.g. `1990`–`1999` for a 1990s Category. When a window is set, items without a premiere year are excluded. |
| `UnwatchedOnly` | Include only items no user has Watched. Watched uses any-user semantics: one play by anyone in the household makes the item Watched for everyone, and a series counts as Watched once any episode is played. |

`SortBy` orders the Matches: `PremiereDate` (default), `CommunityRating`, `Alphabetical`, or `Random` — the Random sort reshuffles on every run.

Each Category has an `Enabled` flag (default: on). A **Disabled Category** is frozen: its Managed Collection is kept but not synchronized, renamed, or cleaned up until the Category is re-enabled or removed. A Disabled Category without a Managed Collection is not given one until it is re-enabled.

## "Because You Watched" Recommendation Collections

Each run picks **Seeds** per user — the items that user recently **User-Watched** inside a lookback window — and groups them into **Genre Groups**: a Seed's Genre Group is the first genre of its genre list, matched case-insensitively, so an item with no genre is never a Seed. Each user gets at most one Recommendation Collection per Genre Group, up to the **Seed count** setting's number of distinct genres, represented by that group's best-ranked Seed. Each Collection is a household-visible BoxSet named "{User} — Because You Watched {SeedTitle}" — the username prefix restores attribution now that the lists are no longer private, and is omitted when the user has no display name — whose members are that Seed's Qualifying Results ranked by similarity, at most 8 of them. Members are linked children, not playlist entries, so a series appears as one whole-work tile and never as a wall of its episodes: 8 members means 8 works.

A **Qualifying Result** is an item that user has not User-Watched — items only other users watched stay eligible — that is similar enough to its Seed to score above zero (3 points per shared genre plus 2 points per shared cast/crew person) and highly rated enough to belong: a community rating of at least 7.0. The 7.0 bar is decided per user: when nothing in that user's unwatched pool reaches it, the bar is waived for that user's run and similarity alone decides Qualifying Results and membership. Seeds rank by their Qualifying Result count, most first (the most recently User-Watched item wins ties), and a Seed grounding no Qualifying Result is never a Seed — no empty Collection can be created.

Three settings on the plugin settings page control the feature:

- A global toggle to build Recommendation Collections (default: on). When off, no Collections are planned and the existing ones are left untouched.
- **Seed count**: the cap on distinct genres each user's Collections span — one Collection per genre, represented by that genre's best-ranked Seed (default: 5).
- **Lookback window**: only items a user has User-Watched within this many days can seed (default: 30).

Collections are reconciled fully every run: for every user the plugin creates, updates (name and members), and deletes the Collections it owns to match the current plan exactly. A Collection whose Seed aged out of the window, lost genre deduplication, or was deleted from the library is removed on a later run. A renamed user's Collections are renamed in place on the next run — the recomputed display name replaces the old one on the same BoxSet, which keeps its id and registry entry; nothing is deleted or re-created for a rename. On the first run after upgrading from the playlist era, the Recommendation Playlists the plugin owns — the Provenance Registry is the ownership proof — are deleted and replaced by the Recommendation Collections. Hand-made collections and playlists are never touched.

Every Recommendation Collection carries a poster, resolved through a fallback chain: the Seed's own poster first, then TMDB when the optional **TMDB API key** setting is configured, then Fanart.tv using the installed Fanart plugin's personal key when present, and the generated default tile as the last resort. Poster materialization is idempotent — steady-state runs do no image work — and a Seed that gains a local poster later wins over an external one.

## Managed Collections: ownership and cleanup

The plugin records the artifacts it owns in a **Provenance Registry**: a JSON state file mapping each Managed Collection to its Category and each Recommendation Collection to its owning user and Seed — all by id. Only plugin-registered artifacts are ever synchronized, renamed, or deleted — hand-made collections and playlists are never adopted, renamed, or touched.

On the first run (or after a lost registry), legacy collections are migrated: a collection named exactly like an enabled Category is adopted, and one named "Netflix - {Category}" is renamed to drop the prefix, then adopted. Upgraded installs also delete the artifacts the registry proves the plugin owns but the current design no longer plans — the playlist-era Recommendation Playlists, superseded by Recommendation Collections, and the user-less household Recommendation Collections of the 1.x era — each deletion logged. The rules are idempotent, so a lost registry re-migrates safely, and a lost or corrupt registry leaves hand-made artifacts untouched forever — the registry stays the only ownership mechanism.

A Managed Collection whose Category was removed from configuration is an **Orphaned Collection**. The **Delete Orphaned Collections** toggle (default: on) decides whether Orphaned Collections are deleted during runs; when off, Orphaned Collections are still logged, but nothing is deleted. Recommendation Collections are not Orphaned Collections: the toggle does not gate them — they are reconciled fully every run (see above).

## Settings at a glance

| Setting | Default | Description |
| --- | --- | --- |
| Max items per category | 50 | Cap on the number of items in each Managed Collection (1–500). Recommendation Collections carry their own fixed 8-item cap and ignore this setting. |
| Remove items that no longer match | on | Sync removes Stale Items from Managed Collections. |
| Delete Orphaned Collections | on | Delete Orphaned Collections during runs; when off they are logged but kept. |
| Build "Because You Watched" Recommendation Collections for each user | on | Global toggle for Recommendation Collections; when off, existing Collections are left untouched. |
| Recommendation seeds | 5 | The cap on distinct genres each user's Recommendation Collections span — one Collection per genre, represented by that genre's best-ranked Seed (1–50). |
| Recommendation lookback (days) | 30 | Only items a user has User-Watched within this window can seed (1–365). |
| TMDB API key | — | Optional. Lets Recommendation Collections fetch posters from The Movie Database when their Seed's poster cannot be resolved locally; otherwise the plugin falls back to Fanart.tv, then the default tile. The key stays on the server and is never logged. |
| Category toggles | on | Enable or disable individual Categories; a Disabled Category stays frozen. |
| Categories JSON | — | Advanced: edit Category rules directly. |

## Category images

Each collection is given a poster tile. The twelve catalog categories ship
curated photographs embedded in the plugin; every pick is recorded with its
source URL, license, and author in `tools/category_photos.json`
(Openverse/Flickr CC and Wikimedia Commons, plus Pexels for a few categories;
CC0 / public-domain preferred, permissive licenses accepted). Unknown or
custom category names fall back to a generated `default` tile that shows the
category name.

To refresh the images:

- `tools/curate_category_images.py` — the curation tool. `search` gathers
  candidate photos from freely-usable sources (Openverse API first, then
  Wikimedia Commons) for visual review; `fetch` downloads the recorded picks,
  applies EXIF orientation before cropping, and writes 500x935 JPEGs into
  `Jellyfin.Plugin.NetflixCategories/assets/`. Picks and provenance live in
  `tools/category_photos.json`.
- `tools/make_category_images.py` — generates any missing tiles (the `default`
  fallback), without clobbering the curated photos.

## Install through Jellyfin's plugin manager

After publishing a release, add this repository URL in Jellyfin:

```text
https://raw.githubusercontent.com/jacobcrny/netflix-for-jellyfin/main/manifest.json
```

Then install **Netflix Categories** from **Dashboard > Plugins > Catalog** and restart Jellyfin.

## Manual build

Requires .NET 10 SDK.

```bash
dotnet publish Jellyfin.Plugin.NetflixCategories/Jellyfin.Plugin.NetflixCategories.csproj -c Release -o artifacts/publish
```

Copy `artifacts/publish/Jellyfin.Plugin.NetflixCategories.dll` to Jellyfin's plugin directory and restart Jellyfin.

## Compatibility

Requires **Jellyfin 12.x** (built and tested against Jellyfin 12.4).

**Users on Jellyfin 10.11 must stay on the [1.2.1 release](https://github.com/jacobcrny/netflix-for-jellyfin/releases/tag/v1.2.1)** — 2.0.0 drops 10.11 support entirely and will not load on it.

Built against:

- Jellyfin.Controller 12.4.0
- Jellyfin.Model 12.4.0
- .NET 10
- target ABI `12.4.0.0`

## Releasing

Every update that should reach catalog users must ship as a version bump plus a
tagged release. The plugin catalog is `manifest.json` on `main`, so an update
that is merged without a tag leaves catalog users on the old version forever.
Never hand-edit `manifest.json` — the Release workflow owns it.

1. Bump `<Version>` and `<AssemblyVersion>` in
   `Jellyfin.Plugin.NetflixCategories/Jellyfin.Plugin.NetflixCategories.csproj`
   and `version:` in `build.yaml`, and refresh the `build.yaml` changelog.
2. Merge the change to `main` and push.
3. Tag and push a three-part version, e.g. `git tag v3.0.0 && git push origin v3.0.0`.

The Release workflow (`.github/workflows/release.yml`) then builds the plugin,
packages the DLL-only zip, derives the target ABI, rewrites `manifest.json`
(single latest entry) and `build.yaml`'s `targetAbi`, commits both to `main`,
and creates the GitHub release with the zip attached and auto-generated notes.
Catalog users pick the update up on their next catalog refresh.
