# Netflix Categories for Jellyfin

A Jellyfin 12.4 plugin that builds and synchronizes Netflix-style Managed Collections: rule-based **Categories** and **"Because You Watched"** Recommendation Collections.

## What it does

The scheduled task **Netflix Categories > Build Netflix Categories** (daily by default) builds and syncs two kinds of Managed Collections:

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

**Recommendation Collections** — "Because You Watched {Title}" collections grounded in what your household recently Watched (see below).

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

Each run picks **Seeds** — the Watched items inside a lookback window with the most **Qualifying Results** — and builds one Recommendation Collection per Seed, named "Because You Watched {Title}", whose members are that Seed's Qualifying Results ranked by similarity. A Qualifying Result is an item no user has Watched that is similar enough to its Seed to score above zero — 3 points per shared genre plus 2 points per shared cast/crew person — and highly rated enough to belong: a community rating of at least 7.0. Seeds are ranked by their Qualifying Result count, most first (the most recently Watched item wins ties), and a Watched item with no Qualifying Results is never a Seed — no empty Recommendation Collection can be created. When no unwatched item in the library reaches 7.0, the rating bar is waived library-wide for the run and similarity alone decides Qualifying Results and membership: the feature degrades instead of vanishing.

Three settings on the plugin settings page control the feature:

- A global toggle to build Recommendation Collections (default: on). When off, existing Recommendation Collections are left untouched.
- **Seed count**: how many Watched items within the lookback window seed collections — those with the most Qualifying Results (default: 5).
- **Lookback window**: only items Watched within this many days can seed (default: 30).

A registered Recommendation Collection whose Seed is no longer selected — it aged out of the window, has no Qualifying Results, or was pushed out of the top Seed count — becomes an **Orphaned Collection**: the existing orphan cleanup (see below) deletes it, so stale, empty collections left behind by earlier runs heal themselves away. A Recommendation Collection whose Seed **item** was deleted from the library is not orphaned: it is kept frozen — its members are never recomputed — and its poster keeps being resolved from external sources.

### Recommendation Collection posters

Each Recommendation Collection carries the poster of its Seed. When the Seed's poster cannot be resolved locally — the Seed item is gone, or it has no local poster image — the plugin resolves a poster from external sources, in order:

1. **TMDB** — when a TMDB API key is configured on the settings page (optional, off by default). An exact provider-id lookup when the Seed's name carries a `{tvdb-…}`, `{tmdb-…}`, or `{imdb-…}` marker; otherwise a title+year search (TV first, then movie).
2. **Fanart.tv** — when the Fanart plugin is installed. Its personal API key is read automatically from the Fanart plugin's own configuration file, so no separate setup is needed; the poster is looked up by the Seed's provider id. A `tmdb-…` token or a missing provider id skips this source (Fanart.tv has no fuzzy name search).
3. **Default tile** — the last resort, so every collection stays visually present.

Fetched posters are cached in the plugin's data directory next to the category tiles; a local Seed poster that appears later wins over an external one. API keys and request URLs are never logged.

## Managed Collections: ownership and cleanup

The plugin records the collections it owns in a **Provenance Registry**: a JSON state file mapping each Managed Collection to its Category or Seed. Only plugin-registered collections are ever synchronized, renamed, or deleted — hand-made collections are never adopted, renamed, or touched.

On the first run (or after a lost registry), legacy collections are migrated: a collection named exactly like an enabled Category is adopted, and one named "Netflix - {Category}" is renamed to drop the prefix, then adopted. The rules are idempotent, so a lost registry re-migrates safely.

A Managed Collection whose Category was removed from configuration, or a registered Recommendation Collection whose Seed is no longer selected — aged out of the lookback window, has no Qualifying Results, or was pushed out of the top Seed count — is an **Orphaned Collection**. A Recommendation Collection whose Seed *item* was deleted from the library is not orphaned — it is kept frozen, with its poster still resolved from external sources (see above). The **Delete Orphaned Collections** toggle (default: on) decides whether Orphaned Collections are deleted during runs; when off, Orphaned Collections are still logged, but nothing is deleted.

## Settings at a glance

| Setting | Default | Description |
| --- | --- | --- |
| Max items per category | 50 | Cap on the number of items in each generated collection (1–500). |
| Remove items that no longer match | on | Sync removes Stale Items from Managed Collections. |
| Delete Orphaned Collections | on | Delete Orphaned Collections during runs; when off they are logged but kept. |
| Build "Because You Watched" Recommendation Collections | on | Global toggle for Recommendation Collections. |
| Recommendation seeds | 5 | How many Watched items within the lookback window seed a Recommendation Collection — those with the most Qualifying Results (1–50). |
| Recommendation lookback (days) | 30 | Only items Watched within this window can seed (1–365). |
| TMDB API key | (empty) | Optional. Enables TMDB poster lookups for Recommendation Collections whose Seed poster cannot be resolved locally; when empty the plugin falls back to Fanart.tv and then the default tile. Never logged. |
| Category toggles | on | Enable or disable individual Categories; a Disabled Category stays frozen. |
| Categories JSON | — | Advanced: edit Category rules directly. |

## Category images

Each collection is given a poster tile. The twelve catalog categories ship
curated photographs embedded in the plugin; every pick is recorded with its
source URL, license, and author in `tools/category_photos.json`
(Openverse/Flickr CC and Wikimedia Commons, plus Pexels for a few categories;
CC0 / public-domain preferred, permissive licenses accepted). Unknown or
custom category names fall back to a generated `default` tile that shows the
category name. Recommendation Collections carry their Seed's poster, with the
external TMDB → Fanart.tv → default-tile fallback chain described in the
"Because You Watched" section above.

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
