# Netflix Categories for Jellyfin

A Jellyfin 10.11.11 plugin that creates Netflix-like category Collections for movies and shows.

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

## Install through Jellyfin's plugin manager

After publishing a release, add this repository URL in Jellyfin:

```text
https://raw.githubusercontent.com/jacobcrny/netflix-for-jellyfin/main/manifest.json
```

Then install **Netflix Categories** from **Dashboard > Plugins > Catalog** and restart Jellyfin.

## Manual build

Requires .NET 9 SDK.

```bash
dotnet publish Jellyfin.Plugin.NetflixCategories/Jellyfin.Plugin.NetflixCategories.csproj -c Release -o artifacts/publish
```

Copy `artifacts/publish/Jellyfin.Plugin.NetflixCategories.dll` to Jellyfin's plugin directory and restart Jellyfin.

## Compatibility

Built against:

- Jellyfin.Controller 10.11.11
- Jellyfin.Model 10.11.11
- .NET 9
- target ABI `10.11.11.0`
