# Netflix Categories for Jellyfin

A Jellyfin 12.4 plugin that creates Netflix-like category Collections for movies and shows.

## What it does

The scheduled task **Netflix Categories > Build Netflix Categories** creates/syncs Jellyfin Collections such as:

- Netflix - New Releases
- Netflix - Trending Now
- Netflix - Popular Movies
- Netflix - Binge-Worthy Shows
- Netflix - Action & Adventure
- Netflix - Comedies
- Netflix - Dramas
- Netflix - Sci-Fi & Fantasy
- Netflix - Family & Kids

Categories are configurable in the plugin settings page. Rules can filter by item type, genres, tags, age, and community rating.

## Category images

Each collection is given a poster tile. The twelve catalog categories ship
real photos (free-to-use, fetched from Wikimedia Commons) embedded in the
plugin. Unknown or custom category names fall back to a generated tile that
shows the category name.

To refresh the images:

- `tools/fetch_category_images.py` — downloads the real photos into
  `Jellyfin.Plugin.NetflixCategories/assets/`.
- `tools/make_category_images.py` — generates any missing tiles (the `default`
  fallback), without clobbering the fetched photos.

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
