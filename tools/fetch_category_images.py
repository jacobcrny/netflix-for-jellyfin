#!/usr/bin/env python3
"""Fetches real category poster images (500x935) from Wikimedia Commons.

Downloads a free-to-use photo per category key and center-crops it to the
poster size (500x935) that the plugin embeds. Replaces the generated tiles
for the catalog categories; the generated `default` tile is still produced
by make_category_images.py for unknown/custom category names.

Two passes: (1) search the Commons API and persist the chosen source URLs
(tools/.picked.json, resumable), (2) download + crop each into assets/.
Throttles between requests and retries 429s, since Commons rate-limits.

Usage: python3 tools/fetch_category_images.py
Requires: python3 with Pillow, and outbound HTTPS (commons.wikimedia.org).
Output: Jellyfin.Plugin.NetflixCategories/assets/<key>.jpg
"""

import io
import json
import pathlib
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

from PIL import Image

W, H = 500, 935
API = "https://commons.wikimedia.org/w/api.php"
UA = "netflix-for-jellyfin/1.2 (https://github.com/jacobcrny/netflix-for-jellyfin) jacobcrny"
PICKED = pathlib.Path(__file__).resolve().parent / ".picked.json"

# key -> Commons full-text search query
QUERIES = {
    "new-releases": "red carpet movie premiere",
    "trending-now": "movie theater marquee lights",
    "popular-movies": "popcorn movie",
    "binge-worthy-shows": "television living room couch",
    "action-adventure": "mountain hiker adventure",
    "comedies": "comedy theatre mask",
    "dramas": "theatre drama mask",
    "scifi-fantasy": "nebula galaxy space",
    "horror": "haunted house night",
    "romance": "red roses bouquet",
    "documentaries": "wildlife nature documentary",
    "family-kids": "children playing park",
}


def http_get(url, tries=8):
    for attempt in range(tries):
        req = urllib.request.Request(url, headers={"User-Agent": UA})
        try:
            with urllib.request.urlopen(req) as r:
                return r.read()
        except urllib.error.HTTPError as exc:
            if exc.code == 429 and attempt < tries - 1:
                time.sleep(3 + 2 * attempt)
                continue
            raise


def load_picked():
    if PICKED.exists():
        try:
            return json.loads(PICKED.read_text())
        except json.JSONDecodeError:
            return {}
    return {}


def save_picked(picked):
    PICKED.write_text(json.dumps(picked, indent=2))


def valid_image(path):
    try:
        with Image.open(path) as im:
            im.verify()
            return im.size == (W, H)
    except Exception:
        return False


def search(query, limit=14):
    params = {
        "action": "query",
        "format": "json",
        "generator": "search",
        "gsrsearch": query,
        "gsrnamespace": 6,
        "gsrlimit": limit,
        "prop": "imageinfo",
        "iiprop": "url|mime|size",
    }
    url = API + "?" + urllib.parse.urlencode(params)
    data = json.load(io.BytesIO(http_get(url)))
    pages = data.get("query", {}).get("pages", {})
    cands = []
    for page in pages.values():
        ii = page.get("imageinfo", [{}])[0]
        w = ii.get("width") or 0
        h = ii.get("height") or 0
        mime = ii.get("mime", "")
        size = ii.get("size") or 0
        url_ = ii.get("url")
        if not url_ or not mime.startswith("image/"):
            continue
        if mime not in ("image/jpeg", "image/png"):
            continue
        if w < 800 or h < 800:
            continue
        if size > 25_000_000:
            continue
        # Prefer portrait, high-resolution sources.
        score = min(w, h) + (2000 if h > w else 0)
        cands.append((score, w, h, url_, page.get("title", "")))
    cands.sort(key=lambda c: c[0], reverse=True)
    return cands


def cover_crop(img):
    """Center-crop to the poster aspect ratio, then resize to 500x935."""
    iw, ih = img.size
    target = W / H
    if iw / ih > target:  # too wide: crop sides
        new_w = int(ih * target)
        left = (iw - new_w) // 2
        src = img.crop((left, 0, left + new_w, ih))
    else:  # too tall: crop top/bottom
        new_h = int(iw / target)
        top = (ih - new_h) // 2
        src = img.crop((0, top, iw, top + new_h))
    return src.resize((W, H), Image.Resampling.LANCZOS)


def main():
    out_dir = pathlib.Path(__file__).resolve().parent.parent / "Jellyfin.Plugin.NetflixCategories" / "assets"
    out_dir.mkdir(parents=True, exist_ok=True)
    picked = load_picked()

    # Pass 1: resolve source URLs (persisted so re-runs don't re-search).
    for key, q in QUERIES.items():
        path = out_dir / f"{key}.jpg"
        if path.exists() and valid_image(path):
            continue
        if key in picked and picked[key].get("url"):
            continue
        cands = search(q)
        if not cands:
            print(f"SKIP {key}: no candidates for {q!r}")
            time.sleep(1.5)
            continue
        top_score, w, h, url, title = cands[0]
        picked[key] = {"url": url, "title": title, "w": w, "h": h}
        save_picked(picked)
        print(f"PICK {key}: {w}x{h}  {title}")
        time.sleep(1.5)

    # Pass 2: download + crop each missing tile.
    for key, q in QUERIES.items():
        path = out_dir / f"{key}.jpg"
        if path.exists() and valid_image(path):
            continue
        if key not in picked:
            print(f"MISS {key}: no source resolved")
            continue
        info = picked[key]
        try:
            blob = http_get(info["url"])
            img = Image.open(io.BytesIO(blob)).convert("RGB")
            img = cover_crop(img)
            img.save(path, "JPEG", quality=88)
            print(f"OK {key}: {info['w']}x{info['h']} -> {path.name}  src={info['title']}")
            time.sleep(2.5)
        except Exception as exc:
            print(f"ERR {key}: {exc}  ({q})")
            time.sleep(3)


if __name__ == "__main__":
    main()
