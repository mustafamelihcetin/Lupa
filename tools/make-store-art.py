"""Draws the Lupa icon, the app's .ico and PNG, and the Microsoft Store images.

Lupa means a loupe, and in Latin a she-wolf. The icon is both: a wolf, the watcher that guards the PC, looking
through a jeweller's loupe that magnifies its eye. Family style, like Kestrel and Dusk: a plated squircle with a
calm Windows-blue gradient lit from the top left (the blue of the blue screen it explains; the
family's other hues are taken: Kestrel orange, Dusk indigo, Sesame teal, Lumen mustard, Rota violet), one ivory symbol with soft volume, one warm accent (the amber loupe rim).

The icon is vector art (src/Lupa/Assets/lupa.svg is the master) rendered with resvg. Small sizes get their own
drawing: from 32 px down the shading and glint go and the strokes thicken; at 20 px and below only the wolf and
the loupe remain.

    python -m pip install resvg-py pillow
    python tools/make-store-art.py <store-folder> [<app-png> <app-ico> <master-svg>]

With an app PNG it also writes lupa-small.png next to it: the small-size drawing at 48 px, for places that show
the icon at 50 px or less.
"""
import io
import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter
import resvg_py

ICO_SIZES = [16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 128, 256]

IVORY, AMBER, INK = "#F6F1E7", "#F2A93B", "#0E3466"

# The right half of the wolf's head, from the crown down to the chin; the left half is its mirror image.
HALF = [("M", 128, 100), ("Q", 146, 98, 156, 88), ("L", 190, 50), ("Q", 196, 46, 197, 54), ("L", 202, 108),
        ("L", 222, 134), ("L", 202, 142), ("L", 212, 162), ("L", 188, 168), ("Q", 166, 196, 128, 214)]


def head_path() -> str:
    right = " ".join(f"{c} " + " ".join(str(v) for v in rest) for c, *rest in HALF)
    left = []
    for k in range(len(HALF) - 1, 0, -1):  # walk back up the right side, mirrored
        seg, prev = HALF[k], HALF[k - 1][-2:]
        if seg[0] == "Q":
            left.append(f"Q {256 - seg[1]} {seg[2]} {256 - prev[0]} {prev[1]}")
        else:
            left.append(f"L {256 - prev[0]} {prev[1]}")
    return f"{right} {' '.join(left)} Z"


def plate_path(inset: float = 0.045, exp: float = 3.4, steps: int = 180) -> str:
    """The family's plate: a superellipse |x|^p + |y|^p = 1, as on Kestrel, Dusk and Sesame."""
    import math
    r, c = 256 * (0.5 - inset), 128
    pts = []
    for i in range(steps):
        a = 2 * math.pi * i / steps
        co, si = math.cos(a), math.sin(a)
        pts.append((c + r * math.copysign(abs(co) ** (2 / exp), co), c + r * math.copysign(abs(si) ** (2 / exp), si)))
    return "M" + " L".join(f"{x:.2f} {y:.2f}" for x, y in pts) + " Z"


def svg(px: int, small: bool = False) -> str:
    """The icon at px pixels. small (32 px and below) drops the shading and glint; tiny (20 px and below) keeps
    only the wolf and the loupe."""
    tiny = px <= 20
    head = head_path()
    plate = plate_path()
    scale = 0.96 if tiny else (0.92 if small else 0.80)
    # Small sizes sit on dark title bars and taskbars: a lighter plate keeps the tile visible there.
    top, bottom = ("#3D9BEB", "#1559A6") if small else ("#2B86D8", "#0C3B78")
    ring_w = 13 if tiny else (9 if small else 6.5)
    ring_r = 38 if tiny else 31
    fill = IVORY if small else f"url(#iv{px})"
    rim = AMBER if small else f"url(#am{px})"
    glint = "" if small else '<path d="M76 112 A24 24 0 0 1 92 102" stroke="#fff" stroke-width="3.5" stroke-linecap="round" fill="none" opacity=".85"/>'
    shadow = "" if small else f'<path d="{head}" fill="#04152E" opacity=".45" filter="url(#sh{px})" transform="translate(0 5)"/>'
    if tiny:
        eyes = f'<circle cx="95" cy="128" r="{ring_r - ring_w / 2}" fill="{INK}"/>'
        nose = ""
    else:
        # The right eye, and the same eye twice the size behind the loupe.
        eyes = (f'<path d="M150 132 Q160 118 172 123 Q162 138 150 132 Z" fill="{INK}"/>'
                f'<path d="M117 132 Q97 108 73 123 Q93 148 117 132 Z" fill="{INK}"/>')
        nose = f'<path d="M117 174 L139 174 L128 188 Z" fill="{INK}" stroke="{INK}" stroke-width="7" stroke-linejoin="round"/>'
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="{px}" height="{px}">
<defs>
<linearGradient id="g{px}" x1="0" y1="0" x2=".6" y2="1"><stop offset="0" stop-color="{top}"/><stop offset="1" stop-color="{bottom}"/></linearGradient>
<radialGradient id="h{px}" cx=".2" cy=".1" r=".8"><stop offset="0" stop-color="#fff" stop-opacity=".18"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></radialGradient>
<linearGradient id="iv{px}" x1=".15" y1="0" x2=".7" y2="1"><stop offset="0" stop-color="#FFFDF7"/><stop offset=".55" stop-color="{IVORY}"/><stop offset="1" stop-color="#E4D9C5"/></linearGradient>
<linearGradient id="am{px}" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#F8C062"/><stop offset="1" stop-color="#E0922A"/></linearGradient>
<filter id="sh{px}" x="-20%" y="-20%" width="140%" height="140%"><feGaussianBlur stdDeviation="6"/></filter>
</defs>
<path d="{plate}" fill="url(#g{px})"/>
<path d="{plate}" fill="url(#h{px})"/>
<path d="{plate}" fill="none" stroke="#fff" stroke-opacity=".14" stroke-width="2"/>
<g transform="translate(128 128) scale({scale}) translate(-128 -132)">{shadow}
<path d="{head}" fill="{fill}" stroke="{fill}" stroke-width="3" stroke-linejoin="round"/>
{eyes}
<circle cx="95" cy="128" r="{ring_r}" fill="none" stroke="{rim}" stroke-width="{ring_w}"/>{glint}
{nose}
</g>
</svg>
'''

def icon(n: int, small: bool | None = None) -> Image.Image:
    data = resvg_py.svg_to_bytes(svg_string=svg(n, n <= 32 if small is None else small), width=n, height=n)
    return Image.open(io.BytesIO(bytes(data))).convert("RGBA")

def backdrop(w: int, h: int) -> Image.Image:
    """Near-black with a blue glow behind the icon, like the Kestrel and Dusk store art."""
    base = Image.new("RGB", (w, h), (12, 16, 24))
    glow = Image.new("L", (w, h), 0)
    r = max(w, h) * 0.42
    ImageDraw.Draw(glow).ellipse([w / 2 - r, h / 2 - r, w / 2 + r, h / 2 + r], fill=150)
    glow = glow.filter(ImageFilter.GaussianBlur(max(w, h) * 0.12))
    return Image.composite(Image.new("RGB", (w, h), (20, 58, 108)), base, glow)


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
    if len(sys.argv) > 4:
        Path(sys.argv[4]).write_text(svg(1024), encoding="utf-8")
    if len(sys.argv) > 3:
        icon(256).save(sys.argv[2])  # in-app PNG
        icon(48, small=True).save(Path(sys.argv[2]).with_name("lupa-small.png"))  # for 16-50 px uses: title bar, small logos
        frames = [icon(n) for n in ICO_SIZES]
        frames[-1].save(sys.argv[3], format="ICO", sizes=[(n, n) for n in ICO_SIZES], append_images=frames[:-1])
    icon(300).save(out / "App tile icon (300x300).png")
    icon(150).save(out / "Logo 150x150.png")
    icon(71).save(out / "Logo 71x71.png")
    art(2160, 2160, 1080).save(out / "Box art 1x1 (2160x2160).png")
    art(1920, 1080, 440).save(out / "Hero 16x9 (1920x1080).png")
    art(1440, 2160, 780).save(out / "Poster 9x16 (1440x2160).png")
    print("ok")
