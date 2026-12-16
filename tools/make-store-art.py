"""Draws the Lupa icon as vector art at any size, the app's .ico and PNG, and the Microsoft Store images.

One literal metaphor, as the Windows app-icon guidelines ask: a loupe (lupa) looking closely at a crack, the
trace a crash leaves. Family style, like Kestrel and Dusk: a plated squircle with a calm two-step gradient lit
from the top left (120 degrees), one ivory symbol, one accent detail. Petrol teal reads as optical glass and
stays apart from Kestrel's orange and Dusk's indigo; the amber crack is its complement.

Every size is drawn on its own rather than scaled down, and small sizes get thicker strokes (the crack is left
out at 16 px, where it would only be noise).

    python -I tools/make-store-art.py <store-folder> [<app-png> <app-ico>]
"""
import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

IVORY = (246, 241, 231)
AMBER = (245, 180, 84)
TOP = (52, 132, 126)      # petrol teal, lit from the top left
BOTTOM = (13, 54, 60)     # deep petrol
GLOW = (104, 178, 166)
GLASS = (9, 36, 42)       # the lens: darker than the plate, so the ivory ring and the crack stand out

ICO_SIZES = [16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 128, 256]


def squircle_mask(n: int, inset: float = 0.045, exp: float = 3.4) -> Image.Image:
    """A superellipse |x|^p + |y|^p <= 1, the family's plate shape."""
    big = n * 4
    m = Image.new("L", (big, big), 0)
    px = m.load()
    r = big * (0.5 - inset)
    c = big / 2
    for y in range(big):
        dy = abs((y + 0.5 - c) / r)
        if dy > 1:
            continue
        xe = (1 - dy ** exp) ** (1 / exp) * r
        x0, x1 = int(c - xe), int(c + xe)
        for x in range(max(0, x0), min(big, x1 + 1)):
            px[x, y] = 255
    return m.resize((n, n), Image.LANCZOS)


def plate(s: int) -> Image.Image:
    """Teal to deep petrol along 120 degrees, with a soft ambient light in the top left."""
    bg = Image.new("RGB", (s, s))
    d = ImageDraw.Draw(bg)
    # 120 degrees: mostly downwards, slightly to the right.
    for y in range(s):
        for x in range(0, s, max(1, s // 256)):
            t = min(1.0, max(0.0, (0.82 * y + 0.30 * x) / (1.12 * s)))
            d.line([(x, y), (x + max(1, s // 256), y)], fill=tuple(int(TOP[i] + (BOTTOM[i] - TOP[i]) * t) for i in range(3)))
    glow = Image.new("L", (s, s), 0)
    ImageDraw.Draw(glow).ellipse([-s * 0.30, -s * 0.35, s * 0.62, s * 0.52], fill=120)
    glow = glow.filter(ImageFilter.GaussianBlur(s * 0.09))
    return Image.composite(Image.new("RGB", (s, s), GLOW), bg, glow)


def symbol(s: int, n: int) -> Image.Image:
    """The loupe and the crack on a transparent layer, at 4x of the final size n."""
    small = n <= 32
    layer = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    cx, cy, r = s * 0.42, s * 0.42, s * (0.25 if small else 0.235)
    ring = s * (0.085 if small else 0.062)
    hw = s * (0.12 if small else 0.10)
    # Handle first, so the ring covers its inner end.
    x0, y0, x1, y1 = cx + r * 0.70, cy + r * 0.70, s * 0.775, s * 0.775
    d.line([(x0, y0), (x1, y1)], fill=IVORY, width=int(hw))
    for (x, y) in ((x0, y0), (x1, y1)):
        d.ellipse([x - hw / 2, y - hw / 2, x + hw / 2, y + hw / 2], fill=IVORY)
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=IVORY)
    ri = r - ring
    d.ellipse([cx - ri, cy - ri, cx + ri, cy + ri], fill=GLASS)
    if n > 16:
        # A crack across the glass: jagged, with one short branch; fewer turns where pixels are few.
        if small:
            lines = [[(-0.06, -0.72), (0.18, -0.18), (-0.16, 0.14), (0.10, 0.72)]]
            pw = s * 0.08
        else:
            lines = [[(-0.04, -0.80), (0.14, -0.42), (-0.08, -0.12), (0.18, 0.20), (-0.04, 0.48), (0.10, 0.80)],
                     [(0.18, 0.20), (0.46, 0.34)]]
            pw = s * 0.042
        for pts in lines:
            path = [(cx + x * ri, cy + y * ri) for x, y in pts]
            d.line(path, fill=AMBER, width=int(pw), joint="curve")
            for x, y in path:
                d.ellipse([x - pw / 2, y - pw / 2, x + pw / 2, y + pw / 2], fill=AMBER)
    return layer


def icon(n: int) -> Image.Image:
    s = n * 4
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    mask = squircle_mask(s)
    img.paste(plate(s), (0, 0), mask)
    # A thin light rim, brightest at the top left, as on Kestrel and Dusk.
    if n >= 32:
        edge = mask.filter(ImageFilter.MinFilter(max(3, (s // 160) | 1)))
        rim = Image.new("L", (s, s), 0)
        rim.paste(mask)
        rim = Image.composite(Image.new("L", (s, s), 0), rim, edge)
        fade = Image.linear_gradient("L").rotate(45, expand=False).resize((s, s))
        rim = Image.composite(rim, Image.new("L", (s, s), 0), Image.eval(fade, lambda v: 255 - v))
        img = Image.alpha_composite(img, Image.merge("RGBA", (*[Image.new("L", (s, s), 255)] * 3, Image.eval(rim, lambda v: v * 70 // 255))))
    sym = symbol(s, n)
    # A soft shadow under the symbol separates the two layers (light symbol on a dark plate, as the guidelines prefer).
    if n >= 32:
        sh = Image.new("RGBA", (s, s), (0, 0, 0, 0))
        sh.paste((4, 20, 24, 120), (0, int(s * 0.012)), sym.split()[3])
        img = Image.alpha_composite(img, sh.filter(ImageFilter.GaussianBlur(s * 0.018)))
    img = Image.alpha_composite(img, sym)
    return img.resize((n, n), Image.LANCZOS)


def backdrop(w: int, h: int) -> Image.Image:
    """Near-black with a teal glow behind the icon, like the Kestrel and Dusk store art."""
    base = Image.new("RGB", (w, h), (14, 19, 21))
    glow = Image.new("L", (w, h), 0)
    r = max(w, h) * 0.42
    ImageDraw.Draw(glow).ellipse([w / 2 - r, h / 2 - r, w / 2 + r, h / 2 + r], fill=150)
    glow = glow.filter(ImageFilter.GaussianBlur(max(w, h) * 0.12))
    return Image.composite(Image.new("RGB", (w, h), (22, 70, 72)), base, glow)


def art(w: int, h: int, icon_size: int) -> Image.Image:
    bg = backdrop(w, h).convert("RGBA")
    ic = icon(icon_size)
    shadow = Image.new("RGBA", bg.size, (0, 0, 0, 0))
    sh = Image.new("L", (icon_size, icon_size), 0)
    sh.paste(ic.split()[3])
    shadow.paste((0, 0, 0, 150), ((w - icon_size) // 2, (h - icon_size) // 2 + icon_size // 30), sh)
    shadow = shadow.filter(ImageFilter.GaussianBlur(icon_size * 0.04))
    bg = Image.alpha_composite(bg, shadow)
    bg.alpha_composite(ic, ((w - icon_size) // 2, (h - icon_size) // 2))
    return bg.convert("RGB")


if __name__ == "__main__":
    out = Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    if len(sys.argv) > 3:
        icon(256).save(sys.argv[2])  # in-app PNG
        frames = [icon(n) for n in ICO_SIZES]
        frames[-1].save(sys.argv[3], format="ICO", sizes=[(n, n) for n in ICO_SIZES], append_images=frames[:-1])
    icon(300).save(out / "App tile icon (300x300).png")
    icon(150).save(out / "Logo 150x150.png")
    icon(71).save(out / "Logo 71x71.png")
    art(2160, 2160, 1080).save(out / "Box art 1x1 (2160x2160).png")
    art(1920, 1080, 440).save(out / "Hero 16x9 (1920x1080).png")
    art(1440, 2160, 780).save(out / "Poster 9x16 (1440x2160).png")
    print("ok")
