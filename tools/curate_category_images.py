#!/usr/bin/env python3
"""Curates the catalog category poster images (500x935) shipped with the plugin.

The twelve catalog categories use curated photographs from freely-usable
sources. Sourcing fans out across source families, in preference order, so a
single rate-limited host can never stall the set:

  1. openverse  Openverse API (api.openverse.org), which aggregates Flickr CC,
                Wikimedia and other open collections. Anonymous access;
                CC0 / public-domain preferred, any permissive license accepted.
  2. commons    Wikimedia Commons API with better-targeted queries.

For personal, non-commercial use, permissive Unsplash/Pexels-style licenses
are also acceptable: such picks are recorded by hand in the pick file (the
`source_family` field says where each image came from) and are fetched and
cropped by this tool exactly like the rest.

Every pick and its provenance — source family, source URL, landing page,
license, author — is recorded in the committed pick file
`tools/category_photos.json`, so the asset set is reproducible.

Two modes:

  search   For each category key, gather candidates from the first source
           family that yields any, and save small preview copies plus a
           `candidates.json` metadata list into `tools/.candidates/<key>/`
           for visual review. Review the previews, then record the chosen
           candidate in `category_photos.json`:

             "<key>": {
               "source_family": "openverse|commons|unsplash|pexels|...",
               "query":   "...",            # the search query used
               "url":     "<direct image>", # downloaded by `fetch`
               "landing_url": "<source page>",
               "license": "cc0|pdm|by|Unsplash|Pexels|...",
               "license_version": "1.0|2.0|4.0|...",
               "license_url": "...",
               "author":  "...",
               "provider": "flickr|commons|...",
               "crop": [x, y]               # optional 0..1 crop-window bias,
                                            # default center (0.5, 0.5)
             }

  fetch    For every key in `category_photos.json`, download the full-
           resolution photo, apply EXIF orientation (ImageOps.exif_transpose)
           BEFORE cropping, crop to the 500x935 poster aspect with the
           recorded bias, and save `assets/<key>.jpg` at JPEG quality 88.

`fetch` is idempotent: a key whose asset already exists and decodes as a valid
500x935 JPEG is skipped unless --force is passed. The generated `default` tile
is never touched here; it remains owned by make_category_images.py as the
fallback for unknown categories and for BYW collections without a Seed poster.

Sourcing is deliberately cheap to retry: each request gets at most 2 attempts
with short backoff (<=5s), and a family that fails or rate-limits for a
category is dropped in favor of the next family. Re-running `search` skips
keys that already have candidates (delete the key's directory or pass --redo
to re-query).

Usage:
  python3 tools/curate_category_images.py search [--keys k1,k2] [--limit N] [--redo]
  python3 tools/curate_category_images.py fetch  [--keys k1,k2] [--force]

Requires: python3 with Pillow, and outbound HTTPS (api.openverse.org,
commons.wikimedia.org, plus the source CDNs).
"""

import argparse
import io
import json
import pathlib
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

from PIL import Image, ImageOps

W, H = 500, 935
OPENVERSE = "https://api.openverse.org/v1/images/"
COMMONS_API = "https://commons.wikimedia.org/w/api.php"
UA = "netflix-for-jellyfin/1.2 (https://github.com/jacobcrny/netflix-for-jellyfin) jacobcrny"
ROOT = pathlib.Path(__file__).resolve().parent.parent
OUT_DIR = ROOT / "Jellyfin.Plugin.NetflixCategories" / "assets"
CANDIDATES_DIR = pathlib.Path(__file__).resolve().parent / ".candidates"
PICKS = pathlib.Path(__file__).resolve().parent / "category_photos.json"

MAX_BYTES = 25_000_000  # skip candidates bigger than this (preview downloads)

# key -> ordered Openverse full-text queries (first that yields candidates wins)
SEARCHES = {
    "new-releases": ["red carpet premiere", "film premiere red carpet", "movie theater marquee"],
    "trending-now": ["movie theater marquee neon night", "cinema entrance lights", "neon sign cinema"],
    "popular-movies": ["popcorn cinema", "popcorn bucket movie time", "cinema seats popcorn"],
    "binge-worthy-shows": ["cozy living room television", "living room couch tv night", "television living room"],
    "action-adventure": ["mountain climber summit", "hiker mountain ridge", "mountaineer snow peak"],
    "comedies": ["stand-up microphone stage", "comedy club stage microphone", "theatre comedy mask"],
    "dramas": ["theatre drama mask", "dramatic stage spotlight", "theater stage red curtain"],
    "scifi-fantasy": ["nebula galaxy space", "fantasy castle mist", "space nebula stars"],
    "horror": ["abandoned house night fog", "haunted house dark", "graveyard fog night", "old house decay"],
    "romance": ["red roses bouquet", "couple silhouette sunset", "rose petals heart"],
    "documentaries": ["wildlife landscape nature", "aerial mountain landscape", "nature landscape mist"],
    "family-kids": ["children playing outdoors park", "family beach silhouette", "kids playing summer"],
}

# key -> ordered Wikimedia Commons queries (fallback family, better-targeted)
COMMONS_QUERIES = {
    "new-releases": ["red carpet film festival", "movie premiere event"],
    "trending-now": ["cinema marquee neon", "movie theater entrance night"],
    "popular-movies": ["popcorn cinema bowl", "movie theater popcorn"],
    "binge-worthy-shows": ["living room television cozy", "television set living room"],
    "action-adventure": ["mountain climber summit ridge", "hiker alpine ridge"],
    "comedies": ["stand-up comedy microphone stage", "comedy club stage", "theatre comedy mask"],
    "dramas": ["theatre masks drama", "theater stage red curtain", "stage spotlight dramatic"],
    "scifi-fantasy": ["nebula Hubble image", "fantasy castle fog", "galaxy stars nebula"],
    "horror": ["abandoned house night", "haunted house dark", "graveyard fog night", "derelict house"],
    "romance": ["red roses bouquet", "couple silhouette sunset", "rose petals heart"],
    "documentaries": ["aerial landscape nature", "wildlife landscape", "mountain fog landscape"],
    "family-kids": ["children playing park", "family beach", "kids playing outdoors summer"],
}

PERMISSIVE = "cc0,pdm"  # preferred licenses; retried without the filter if sparse


class FamilyUnavailable(Exception):
    """A source family failed or rate-limited for this category; drop it."""


def http_get(url, tries=2):
    """GET with at most 2 attempts and short backoff (<=5s), per sourcing policy."""
    delay = 2.0
    for attempt in range(tries):
        req = urllib.request.Request(url, headers={"User-Agent": UA})
        try:
            with urllib.request.urlopen(req, timeout=60) as r:
                return r.read()
        except urllib.error.HTTPError as exc:
            if exc.code in (429, 500, 502, 503, 504) and attempt < tries - 1:
                time.sleep(min(delay, 5.0))
                delay *= 2
                continue
            raise FamilyUnavailable(f"HTTP {exc.code} for {url}") from exc
        except (urllib.error.URLError, TimeoutError, OSError) as exc:
            if attempt < tries - 1:
                time.sleep(min(delay, 5.0))
                delay *= 2
                continue
            raise FamilyUnavailable(f"{exc} for {url}") from exc


def load_picks():
    if PICKS.exists():
        return json.loads(PICKS.read_text())
    return {}


def valid_image(path):
    try:
        with Image.open(path) as im:
            im.verify()
            return im.size == (W, H)
    except Exception:
        return False


def openverse_candidates(query, limit):
    params = {
        "q": query,
        "page_size": limit,
        "extension": "jpg",
        "aspect_ratio": "tall",  # portrait, poster-friendly
    }
    url = OPENVERSE + "?" + urllib.parse.urlencode(params)
    data = json.load(io.BytesIO(http_get(url)))
    results = data.get("results", [])
    if len(results) < 4:  # widen: drop the license preference
        params.pop("license", None)
        url2 = OPENVERSE + "?" + urllib.parse.urlencode(params)
        more = json.load(io.BytesIO(http_get(url2))).get("results", [])
        results += [r for r in more if r["id"] not in {x["id"] for x in results}]
    return [{
        "id": r.get("id"),
        "title": r.get("title"),
        "url": r.get("url"),
        "landing_url": r.get("foreign_landing_url"),
        "license": r.get("license"),
        "license_version": r.get("license_version"),
        "license_url": r.get("license_url"),
        "author": r.get("creator"),
        "provider": r.get("provider") or "openverse",
        "width": r.get("width"),
        "height": r.get("height"),
    } for r in results]


def commons_candidates(query, limit):
    params = {
        "action": "query", "format": "json", "generator": "search",
        "gsrsearch": query, "gsrnamespace": 6, "gsrlimit": limit,
        "prop": "imageinfo", "iiprop": "url|mime|size|extmetadata",
    }
    url = COMMONS_API + "?" + urllib.parse.urlencode(params)
    data = json.load(io.BytesIO(http_get(url)))
    pages = data.get("query", {}).get("pages", {})
    out = []
    for page in pages.values():
        ii = page.get("imageinfo", [{}])[0]
        mime = ii.get("mime", "")
        w, h = ii.get("width") or 0, ii.get("height") or 0
        size = ii.get("size") or 0
        u = ii.get("url")
        if not u or mime not in ("image/jpeg", "image/png") or w < 800 or h < 800 or size > MAX_BYTES:
            continue
        ext = ii.get("extmetadata", {})
        out.append({
            "id": page.get("title"),
            "title": page.get("title"),
            "url": u,
            "landing_url": "https://commons.wikimedia.org/wiki/" + urllib.parse.quote(page.get("title", "")),
            "license": (ext.get("LicenseShortName", {}) or {}).get("value"),
            "license_version": "",
            "license_url": (ext.get("LicenseUrl", {}) or {}).get("value"),
            "author": (ext.get("Artist", {}) or {}).get("value"),
            "provider": "commons",
            "width": w, "height": h,
        })
    # Prefer portrait, high-resolution sources.
    out.sort(key=lambda c: min(c["width"], c["height"]) + (2000 if c["height"] > c["width"] else 0), reverse=True)
    return out


def families(key):
    return (("openverse", SEARCHES[key]), ("commons", COMMONS_QUERIES[key]))


def gather(key, limit):
    """First family that yields candidates wins; return (family, [candidates])."""
    for family, queries in families(key):
        cands = []
        for query in queries:
            try:
                fn = openverse_candidates if family == "openverse" else commons_candidates
                cands = fn(query, limit)
            except FamilyUnavailable as exc:
                print(f"  .. {key}/{family}: {exc} -- dropping family")
                cands = []
            if cands:
                for c in cands:
                    c["query"] = query
                return family, cands
            time.sleep(1.0)
    return None, []


def do_search(keys, limit, redo=False):
    CANDIDATES_DIR.mkdir(parents=True, exist_ok=True)
    for key in keys:
        out = CANDIDATES_DIR / key
        out.mkdir(parents=True, exist_ok=True)
        if (out / "candidates.json").exists() and not redo:
            print(f"== {key}: candidates already present (delete {out} to redo)")
            continue
        family, cands = gather(key, limit)
        if not cands:
            print(f"== {key}: NO candidates from any family")
            continue
        saved = []
        for i, c in enumerate(cands[:limit], 1):
            entry = dict(c, idx=i)
            entry.pop("query", None)
            try:
                blob = http_get(c["url"])
                if len(blob) > MAX_BYTES:
                    raise FamilyUnavailable("too large")
                im = ImageOps.exif_transpose(Image.open(io.BytesIO(blob))).convert("RGB")
                im.thumbnail((320, 600), Image.Resampling.LANCZOS)
                preview = out / f"{i:02d}.jpg"
                im.save(preview, "JPEG", quality=80)
                entry["preview"] = preview.name
            except Exception as exc:
                entry["preview_error"] = str(exc)
            saved.append(entry)
            print(f"CAND {key} {i:02d} [{family}] {c.get('license')} {c.get('width')}x{c.get('height')} "
                  f"{c.get('author')!r} :: {c.get('title')!r}")
            time.sleep(0.5)
        (out / "candidates.json").write_text(json.dumps({"source_family": family, "candidates": saved}, indent=2))
        print(f"== {key}: {len(saved)} candidates via {family} -> {out}")


def cover_crop(img, bias=(0.5, 0.5)):
    """Apply EXIF orientation, then crop to the poster aspect around `bias`."""
    img = ImageOps.exif_transpose(img)
    iw, ih = img.size
    target = W / H
    bx = min(max(bias[0], 0.0), 1.0)
    by = min(max(bias[1], 0.0), 1.0)
    if iw / ih > target:  # too wide: crop sides
        new_w = int(ih * target)
        left = int((iw - new_w) * bx)
        src = img.crop((left, 0, left + new_w, ih))
    else:  # too tall: crop top/bottom
        new_h = int(iw / target)
        top = int((ih - new_h) * by)
        src = img.crop((0, top, iw, top + new_h))
    return src.resize((W, H), Image.Resampling.LANCZOS)


def do_fetch(keys, force):
    picks = load_picks()
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    for key in keys:
        path = OUT_DIR / f"{key}.jpg"
        if path.exists() and valid_image(path) and not force:
            print(f"keep {key} (already present; --force to replace)")
            continue
        pick = picks.get(key)
        if not pick or not pick.get("url"):
            print(f"MISS {key}: no pick recorded in {PICKS.name}")
            continue
        try:
            blob = http_get(pick["url"])
            img = Image.open(io.BytesIO(blob)).convert("RGB")
            img = cover_crop(img, tuple(pick.get("crop", (0.5, 0.5))))
            img.save(path, "JPEG", quality=88)
            print(f"OK   {key}: [{pick.get('source_family')}] {pick.get('license')} "
                  f"by {pick.get('author')!r} :: {pick['url']}")
            time.sleep(1.0)
        except Exception as exc:
            print(f"ERR  {key}: {exc}")
            time.sleep(2.0)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("mode", choices=["search", "fetch"])
    ap.add_argument("--keys", help="comma-separated subset of category keys")
    ap.add_argument("--limit", type=int, default=6, help="candidates per category (search)")
    ap.add_argument("--force", action="store_true", help="fetch: replace existing assets")
    ap.add_argument("--redo", action="store_true", help="search: re-query keys with existing candidates")
    args = ap.parse_args()

    keys = args.keys.split(",") if args.keys else list(SEARCHES)
    unknown = [k for k in keys if k not in SEARCHES]
    if unknown:
        ap.error(f"unknown keys: {unknown}")

    if args.mode == "search":
        do_search(keys, args.limit, redo=args.redo)
    else:
        do_fetch(keys, args.force)


if __name__ == "__main__":
    sys.exit(main())