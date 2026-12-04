#!/usr/bin/env python3
"""
Generates the ribbon icons for the First Person View add-in.

Design rules, so the four read as one family in the Tool Add-ins panel:

  * every icon is a rounded-square plate with a vertical gradient in its own
    accent colour, a darker 1px rim, and a white glyph on top. At 16px a bare
    glyph on transparency disappears into whatever the ribbon background is;
    a plate gives it guaranteed contrast either way.
  * the glyph occupies a fixed inset of the plate, so the four have the same
    visual weight even though the shapes differ.
  * everything is drawn at 8x and LANCZOS-downsampled. Drawing directly at 16px
    gives ragged diagonals; supersampling is what makes the walking figure and
    the "?" legible at that size.

Run:  python3 make_icons.py
"""

from PIL import Image, ImageDraw, ImageFont

S = 8  # supersample factor
FONT_BOLD = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"
WHITE = (255, 255, 255, 255)

# accent = (top of gradient, bottom of gradient, rim)
ACCENTS = {
    "view":  ((0x22, 0xC7, 0xE8), (0x00, 0x77, 0xA8), (0x00, 0x4C, 0x6B)),
    "start": ((0x54, 0xD1, 0x66), (0x1F, 0x7A, 0x33), (0x12, 0x4E, 0x21)),
    "stop":  ((0xF2, 0x6C, 0x63), (0xA6, 0x2B, 0x24), (0x6E, 0x18, 0x13)),
    "help":  ((0x74, 0xA3, 0xF5), (0x2C, 0x5B, 0xB8), (0x1B, 0x3A, 0x7A)),
    "settings": ((0xB0, 0xB8, 0xC4), (0x5A, 0x63, 0x70), (0x33, 0x3A, 0x44)),
}


def plate(size, accent):
    """Rounded-square background with a vertical gradient and a darker rim."""
    top, bottom, rim = ACCENTS[accent]
    s = size * S
    radius = int(s * 0.22)

    # Gradient first, full bleed, then punch it out with a rounded-rect mask.
    grad = Image.new("RGBA", (s, s))
    gd = ImageDraw.Draw(grad)
    for y in range(s):
        t = y / max(1, s - 1)
        gd.line(
            [(0, y), (s, y)],
            fill=(
                round(top[0] + (bottom[0] - top[0]) * t),
                round(top[1] + (bottom[1] - top[1]) * t),
                round(top[2] + (bottom[2] - top[2]) * t),
                255,
            ),
        )

    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, s - 1, s - 1], radius, fill=255)

    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    img.paste(grad, (0, 0), mask)

    # Rim, and a soft highlight along the top edge so the plate has some depth.
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius, outline=rim + (255,), width=max(1, S // 2))
    # The inner highlight is 32px-only: at 16px the rim and the highlight land on
    # adjacent pixels and read as a doubled, busy frame that eats the glyph's room.
    if size > 16:
        d.rounded_rectangle(
            [S, S, s - 1 - S, s - 1 - S], radius - S, outline=(255, 255, 255, 46), width=max(1, S // 2)
        )
    return img, d, s


def finish(img, size, name):
    """Downsample and write both .ico and .png."""
    out = img.resize((size, size), Image.LANCZOS)
    out.save(f"{name}_{size}.png")
    out.save(f"{name}_{size}.ico", sizes=[(size, size)])


def glyph_text(d, s, ch, scale=0.62, dy=0.0, fill=WHITE):
    """
    Centre a font glyph on its INK box, not its advance box.

    The two differ a lot for characters like '?' - the advance box carries the
    side bearings and the descender space, so centring on it leaves the glyph
    sitting visibly high and left. At 16px that misalignment is the whole icon.
    """
    f = ImageFont.truetype(FONT_BOLD, int(s * scale))
    l, t, r, b = d.textbbox((0, 0), ch, font=f)
    d.text((s / 2 - (l + r) / 2, s / 2 - (t + b) / 2 + s * dy), ch, font=f, fill=fill)


def icon_view(size):
    """
    Crosshair in a reticle ring - the aiming mark the plugin draws in the view.

    Ring + four gapped arms + centre dot is six independent features inside sixteen
    pixels, and downsampled they merge into a smudge. So the 16px version keeps only
    the two that carry the meaning: the ring and the dot. A bare plus was tried and
    rejected - it reads as "New", not as a sight.
    """
    img, d, s = plate(size, "view")
    c = s / 2
    small = size <= 16

    if small:
        w = max(1, int(s * 0.075))
        ring = s * 0.30
        dot = s * 0.085
        d.ellipse([c - ring, c - ring, c + ring, c + ring], outline=WHITE, width=w)
        d.ellipse([c - dot, c - dot, c + dot, c + dot], fill=WHITE)
        finish(img, size, "FirstPersonView")
        return

    w = max(1, int(s * 0.055))
    ring = s * 0.28
    d.ellipse([c - ring, c - ring, c + ring, c + ring], outline=WHITE, width=w)

    arm_out, arm_in = s * 0.40, s * 0.13
    for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
        d.line(
            [(c + dx * arm_in, c + dy * arm_in), (c + dx * arm_out, c + dy * arm_out)],
            fill=WHITE,
            width=w,
        )

    dot = s * 0.045
    d.ellipse([c - dot, c - dot, c + dot, c + dot], fill=WHITE)
    finish(img, size, "FirstPersonView")


def icon_start(size):
    """A walking figure - mid-stride, so it reads as motion rather than a person."""
    img, d, s = plate(size, "start")
    w = max(1, int(s * (0.105 if size <= 16 else 0.085)))

    # Head
    hr = s * 0.085
    hx, hy = s * 0.50, s * 0.235
    d.ellipse([hx - hr, hy - hr, hx + hr, hy + hr], fill=WHITE)

    # Spine, leaning forward slightly
    d.line([(s * 0.485, s * 0.335), (s * 0.545, s * 0.575)], fill=WHITE, width=w)

    # Arms: one forward, one back
    d.line([(s * 0.505, s * 0.395), (s * 0.30, s * 0.47)], fill=WHITE, width=w)
    d.line([(s * 0.515, s * 0.415), (s * 0.72, s * 0.36)], fill=WHITE, width=w)

    # Legs: a clear stride
    d.line([(s * 0.545, s * 0.575), (s * 0.34, s * 0.775)], fill=WHITE, width=w)
    d.line([(s * 0.545, s * 0.575), (s * 0.70, s * 0.70)], fill=WHITE, width=w)
    d.line([(s * 0.70, s * 0.70), (s * 0.695, s * 0.80)], fill=WHITE, width=w)

    finish(img, size, "FirstPersonStart")


def icon_stop(size):
    """A filled square - the universal stop mark, and unmistakable at 16px."""
    img, d, s = plate(size, "stop")
    a, b = s * 0.315, s * 0.685
    d.rounded_rectangle([a, a, b, b], radius=int(s * 0.07), fill=WHITE)
    finish(img, size, "FirstPersonStop")


def icon_help(size):
    """A question mark, drawn from a real font glyph rather than hand-built arcs."""
    img, d, s = plate(size, "help")
    glyph_text(d, s, "?", scale=0.70)
    finish(img, size, "FirstPersonHelp")


def icon_settings(size):
    """
    A gear. At 16px the teeth are dropped for a ring with a hole - eight teeth on a
    sixteen-pixel disc is roughly one pixel per tooth, which downsamples to a fuzzy
    circle and reads as worse than no teeth at all.
    """
    import math

    img, d, s = plate(size, "settings")
    c = s / 2

    if size <= 16:
        outer, inner = s * 0.30, s * 0.13
        d.ellipse([c - outer, c - outer, c + outer, c + outer],
                  outline=WHITE, width=max(1, int(s * 0.10)))
        d.ellipse([c - inner, c - inner, c + inner, c + inner], fill=WHITE)
        finish(img, size, "FirstPersonSettings")
        return

    teeth = 8
    body = s * 0.26
    tip = s * 0.37
    half = math.pi / teeth * 0.42

    for i in range(teeth):
        angle = (2 * math.pi * i) / teeth
        points = []
        for radius, offset in ((body, half * 1.7), (tip, half), (tip, -half), (body, -half * 1.7)):
            points.append((c + radius * math.cos(angle + offset),
                           c + radius * math.sin(angle + offset)))
        d.polygon(points, fill=WHITE)

    d.ellipse([c - body, c - body, c + body, c + body], fill=WHITE)

    # Punched back out to the plate gradient, so the hub reads as a hole rather than a dot.
    hub = s * 0.11
    plate_only, _, _ = plate(size, "settings")
    hole = plate_only.crop((int(c - hub), int(c - hub), int(c + hub) + 1, int(c + hub) + 1))
    mask = Image.new("L", hole.size, 0)
    ImageDraw.Draw(mask).ellipse([0, 0, hole.size[0] - 1, hole.size[1] - 1], fill=255)
    img.paste(hole, (int(c - hub), int(c - hub)), mask)

    finish(img, size, "FirstPersonSettings")


for px in (16, 32):
    icon_view(px)
    icon_start(px)
    icon_stop(px)
    icon_help(px)
    icon_settings(px)

print("wrote 20 files")
