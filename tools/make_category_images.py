#!/usr/bin/env python3
"""Generates the category poster images (500x935) embedded in the plugin.

Usage: python3 tools/make_category_images.py
Requires: python3 with Pillow. Output: Jellyfin.Plugin.NetflixCategories/assets/*.jpg
"""

from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

WIDTH, HEIGHT = 500, 935
FONT_BOLD = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"
FONT_REGULAR = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"

# key: (title, top color, bottom color, accent color)
CATEGORIES = {
    "new-releases": ("New Releases", (35, 42, 100), (11, 15, 36), (124, 134, 255)),
    "trending-now": ("Trending Now", (110, 31, 46), (20, 7, 9), (255, 90, 95)),
    "popular-movies": ("Popular Movies", (110, 85, 34), (23, 17, 5), (255, 184, 77)),
    "binge-worthy-shows": ("Binge-Worthy Shows", (31, 94, 94), (8, 18, 18), (77, 216, 216)),
    "action-adventure": ("Action & Adventure", (122, 58, 23), (23, 10, 5), (255, 138, 61)),
    "comedies": ("Comedies", (94, 106, 31), (18, 21, 8), (232, 224, 77)),
    "dramas": ("Dramas", (78, 46, 110), (20, 10, 30), (176, 124, 255)),
    "scifi-fantasy": ("Sci-Fi & Fantasy", (31, 78, 110), (8, 18, 30), (77, 200, 255)),
    "horror": ("Horror", (94, 26, 26), (23, 5, 5), (255, 77, 77)),
    "romance": ("Romance", (110, 46, 78), (30, 10, 20), (255, 110, 150)),
    "documentaries": ("Documentaries", (58, 78, 110), (16, 20, 30), (143, 168, 255)),
    "family-kids": ("Family & Kids", (46, 110, 58), (10, 30, 18), (94, 232, 124)),
    "default": ("Collection", (51, 58, 78), (16, 18, 26), (154, 165, 200)),
}

GLYPH_CENTER_Y = 340
GLYPH_SCALE = 260.0


def gradient(top, bottom):
    """Vertical gradient from top color to bottom color."""
    img = Image.new("RGB", (WIDTH, HEIGHT))
    px = img.load()
    for y in range(HEIGHT):
        t = y / (HEIGHT - 1)
        r = int(top[0] + (bottom[0] - top[0]) * t)
        g = int(top[1] + (bottom[1] - top[1]) * t)
        b = int(top[2] + (bottom[2] - top[2]) * t)
        for x in range(WIDTH):
            px[x, y] = (r, g, b)
    return img


def soft_glow(img, accent):
    """Radial soft glow behind the glyph."""
    overlay = Image.new("RGBA", (WIDTH, HEIGHT), (0, 0, 0, 0))
    d = ImageDraw.Draw(overlay)
    cx, cy = WIDTH // 2, GLYPH_CENTER_Y
    for radius in range(int(GLYPH_SCALE), 0, -8):
        alpha = int(26 * (1 - radius / GLYPH_SCALE))
        d.ellipse([cx - radius, cy - radius, cx + radius, cy + radius], fill=(*accent, alpha))
    return Image.alpha_composite(img.convert("RGBA"), overlay)


def wrap_text(text, font, max_w):
    words = text.split(" ")
    lines = []
    line = ""
    for w in words:
        trial = (line + " " + w).strip()
        if font.getlength(trial) > max_w and line:
            lines.append(line)
            line = w
        else:
            line = trial
    if line:
        lines.append(line)
    return lines


def draw_glyph(name, draw, cx, cy, s):
    white = (255, 255, 255, 52)
    outline = (255, 255, 255, 80)
    dark = (10, 12, 20, 120)
    if name == "new-releases":
        for ang in (0, 45, 90, 135):
            import math
            import math as m
            dx, dy = m.cos(math.radians(ang)) * 1, m.sin(math.radians(ang)) * 1
            for sign in (1, -1):
                px, py = cx + sign * dx * s * 1.05, cy + sign * dy * s * 1.05
                draw.line([(cx, cy), (px, py)], fill=outline, width=14)
        draw.ellipse([cx - 34, cy - 34, cx + 34, cy + 34], fill=white)
    elif name == "trending-now":
        draw.polygon([(cx, cy - s), (cx - s * 0.62, cy + s * 0.35), (cx - s * 0.22, cy + s * 0.35),
                      (cx - s * 0.22, cy + s), (cx + s * 0.22, cy + s), (cx + s * 0.22, cy + s * 0.35),
                      (cx + s * 0.62, cy + s * 0.35)], fill=white)
    elif name == "popular-movies":
        r = 26
        draw.rounded_rectangle([cx - s * 0.8, cy - s * 0.8, cx + s * 0.8, cy + s * 0.8],
                                radius=r * 2, outline=outline, width=16)
        draw.polygon([(cx - s * 0.35, cy - s * 0.45), (cx - s * 0.35, cy + s * 0.45), (cx + s * 0.5, cy)], fill=white)
    elif name == "binge-worthy-shows":
        draw.ellipse([cx - s, cy - s, cx + s, cy + s], outline=outline, width=18)
        draw.polygon([(cx - s * 0.3, cy - s * 0.4), (cx - s * 0.3, cy + s * 0.4), (cx + s * 0.45, cy)], fill=white)
    elif name == "action-adventure":
        draw.polygon([(cx + s * 0.3, cy - s), (cx - s * 0.75, cy + s * 0.1), (cx - s * 0.2, cy + s * 0.1),
                      (cx - s * 0.3, cy + s), (cx + s * 0.7, cy - s * 0.15), (cx + s * 0.15, cy - s * 0.15)], fill=white)
    elif name == "comedies":
        draw.ellipse([cx - s, cy - s, cx + s, cy + s], outline=outline, width=18)
        for ex in (-1, 1):
            draw.ellipse([cx + ex * s * 0.42 - 20, cy - s * 0.35 - 20,
                          cx + ex * s * 0.42 + 20, cy - s * 0.35 + 20], fill=white)
        draw.arc([cx - s * 0.55, cy + s * 0.05, cx + s * 0.55, cy + s * 0.8], start=200, end=340,
                 fill=white, width=16)
    elif name == "dramas":
        for mx in (-1, 1):
            x = cx + mx * s * 0.55
            draw.rounded_rectangle([x - s * 0.42, cy - s * 0.75, x + s * 0.42, cy + s * 0.75],
                                   radius=40, outline=outline, width=14)
            for ex in (-1, 1):
                draw.ellipse([x + ex * s * 0.18 - 12, cy - s * 0.35 - 12,
                              x + ex * s * 0.18 + 12, cy - s * 0.35 + 12], fill=white)
            if mx == -1:
                draw.arc([x - s * 0.25, cy + s * 0.25, x + s * 0.25, cy + s * 0.55], start=200, end=340, fill=white, width=12)
            else:
                draw.arc([x - s * 0.25, cy + s * 0.1, x + s * 0.25, cy + s * 0.4], start=200, end=340, fill=white, width=12)
    elif name == "scifi-fantasy":
        draw.ellipse([cx - s * 0.55, cy - s * 0.55, cx + s * 0.55, cy + s * 0.55], fill=white)
        draw.ellipse([cx - s, cy - s * 0.42, cx + s, cy + s * 0.42], outline=outline, width=16)
    elif name == "horror":
        draw.pieslice([cx - s * 0.8, cy - s * 0.8, cx + s * 0.8, cy + s * 0.8], start=180, end=360, fill=white)
        draw.rectangle([cx - s * 0.8, cy - s * 0.8, cx + s * 0.8, cy + s * 0.45], fill=white)
        draw.polygon([(cx - s * 0.8, cy + s * 0.45), (cx - s * 0.53, cy + s * 0.7), (cx - s * 0.27, cy + s * 0.45),
                      (cx, cy + s * 0.7), (cx + s * 0.27, cy + s * 0.45), (cx + s * 0.53, cy + s * 0.7),
                      (cx + s * 0.8, cy + s * 0.45)], fill=white)
        for ex in (-1, 1):
            draw.ellipse([cx + ex * s * 0.3 - 16, cy - s * 0.35, cx + ex * s * 0.3 + 16, cy - s * 0.35 + 40], fill=dark)
    elif name == "romance":
        r = s * 0.42
        draw.ellipse([cx - s * 0.8 - r, cy - s * 0.55 - r, cx - s * 0.8 + r, cy - s * 0.55 + r], fill=white)
        draw.ellipse([cx + s * 0.8 - r, cy - s * 0.55 - r, cx + s * 0.8 + r, cy - s * 0.55 + r], fill=white)
        draw.polygon([(cx - s * 0.8 - r, cy - s * 0.55), (cx + s * 0.8 + r, cy - s * 0.55), (cx, cy + s * 0.9)], fill=white)
    elif name == "documentaries":
        draw.rounded_rectangle([cx - s * 0.85, cy - s * 0.6, cx + s * 0.85, cy + s * 0.75], radius=30, outline=outline, width=16)
        draw.ellipse([cx - s * 0.3, cy - s * 0.25, cx + s * 0.3, cy + s * 0.35], outline=white, width=18)
        draw.rounded_rectangle([cx - s * 0.85, cy - s * 0.85, cx - s * 0.35, cy - s * 0.6], radius=12, fill=white)
    elif name == "family-kids":
        draw.polygon([(cx, cy - s * 0.9), (cx - s * 0.9, cy - s * 0.1), (cx + s * 0.9, cy - s * 0.1)], fill=white)
        draw.rectangle([cx - s * 0.7, cy - s * 0.1, cx + s * 0.7, cy + s * 0.8], outline=outline, width=16)
        draw.rectangle([cx - s * 0.2, cy + s * 0.2, cx + s * 0.2, cy + s * 0.8], fill=white)
    else:  # default
        r = s * 0.42
        for (ox, oy) in ((-1, -1), (1, -1), (-1, 1), (1, 1)):
            draw.rounded_rectangle([cx + ox * r - s * 0.38, cy + oy * r - s * 0.38,
                                    cx + ox * r + s * 0.38, cy + oy * r + s * 0.38], radius=26,
                                   outline=outline, width=14)


def render(key, title, top, bottom, accent):
    img = gradient(top, bottom).convert("RGBA")
    img = soft_glow(img, accent)
    d = ImageDraw.Draw(img)
    draw_glyph(key, d, WIDTH // 2, GLYPH_CENTER_Y, GLYPH_SCALE)

    # bottom vignette for text readability
    vign = Image.new("RGBA", (WIDTH, HEIGHT), (0, 0, 0, 0))
    vd = ImageDraw.Draw(vign)
    for y in range(HEIGHT - 360, HEIGHT):
        t = (y - (HEIGHT - 360)) / 360
        a = int(170 * t * t)
        vd.line([(0, y), (WIDTH, y)], fill=(0, 0, 0, a))
    img = Image.alpha_composite(img, vign)
    d = ImageDraw.Draw(img)

    safe_w = 440.0
    # Shrink the font until the longest single word fits the safe width,
    # so long names (e.g. "Documentaries") never run off the tile edges.
    size = 72
    while size > 28:
        f = ImageFont.truetype(FONT_BOLD, size)
        longest = max((f.getlength(w) for w in title.split(" ")), default=0)
        if longest <= safe_w:
            break
        size -= 2
    font_title = ImageFont.truetype(FONT_BOLD, size)
    lines = wrap_text(title, font_title, safe_w)
    line_height = int(size * 1.28)
    total = line_height * len(lines)
    y = HEIGHT - 170 - total
    for line in lines:
        w = d.textlength(line, font=font_title)
        d.text((WIDTH // 2 - w // 2, y + max(3, size // 22)), line, font=font_title, fill=(0, 0, 0, 180))
        d.text((WIDTH // 2 - w // 2, y), line, font=font_title, fill=(255, 255, 255, 255))
        y += line_height

    bar_y = y + 6
    d.rounded_rectangle([WIDTH // 2 - 60, bar_y, WIDTH // 2 + 60, bar_y + 8], radius=4, fill=(*accent, 255))

    return img.convert("RGB")


def main():
    out_dir = Path(__file__).resolve().parent.parent / "Jellyfin.Plugin.NetflixCategories" / "assets"
    out_dir.mkdir(parents=True, exist_ok=True)
    for key, (title, top, bottom, accent) in CATEGORIES.items():
        path = out_dir / f"{key}.jpg"
        if path.exists():
            # Curated photos are managed by curate_category_images.py; only
            # fill missing tiles (notably `default`) so we never clobber them.
            print(f"keep {path.name} (already present)")
            continue
        img = render(key, title, top, bottom, accent)
        img.save(path, "JPEG", quality=88)
        print(f"wrote {path}")


if __name__ == "__main__":
    main()
