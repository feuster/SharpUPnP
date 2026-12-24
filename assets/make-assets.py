# Draws the icons and setup pictures from the "Triad" design into assets/ (needs Pillow): py -3.13 assets/make-assets.py
# The vector originals are in icons/svg; the shapes and colours here follow them.
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

here = Path(__file__).parent
BLUE, WHITE, LIME = "#1E3A8A", "#FFFFFF", "#BEF264"
S = 4  # drawn this much larger, then scaled down for smooth edges
NODES = {"server": (128, 72), "player": (188, 180), "controller": (68, 180)}


def polygon(draw, points, color, width):
    """A closed outline with round corners."""
    pts = [(x * S, y * S) for x, y in points]
    draw.line(pts + pts[:1], fill=color, width=round(width * S), joint="curve")
    r = width * S / 2
    for x, y in pts:
        draw.ellipse((x - r, y - r, x + r, y + r), fill=color)


def icon(app, size, small=False):
    """One icon; app None lights all three shapes (the setup's own icon)."""
    img = Image.new("RGBA", (256 * S, 256 * S))
    draw = ImageDraw.Draw(img)
    draw.rounded_rectangle((0, 0, 256 * S - 1, 256 * S - 1), 24 * S, fill=BLUE)
    if small and app:
        if app == "server":
            draw.rounded_rectangle((56 * S, 56 * S, 200 * S, 200 * S), 16 * S, fill=LIME)
        elif app == "player":
            draw.polygon([(72 * S, 48 * S), (216 * S, 128 * S), (72 * S, 208 * S)], fill=LIME)
        else:
            draw.ellipse((44 * S, 44 * S, 212 * S, 212 * S), fill=LIME)
    else:
        layer = Image.new("RGBA", img.size)
        polygon(ImageDraw.Draw(layer), list(NODES.values()), WHITE, 10)
        layer.putalpha(layer.getchannel("A").point(lambda a: a * 45 // 100))
        img.alpha_composite(layer)

        def look(name):
            if app is None:
                return LIME, 1.0
            return (LIME, 1.2) if name == app else (WHITE, 0.8)

        color, k = look("server")
        x, y = NODES["server"]
        draw.rounded_rectangle(((x - 34 * k) * S, (y - 34 * k) * S, (x + 34 * k) * S, (y + 34 * k) * S), 8 * k * S, fill=color)
        color, k = look("player")
        x, y = NODES["player"]
        points = [(x - 30 * k, y - 38 * k), (x + 38 * k, y), (x - 30 * k, y + 38 * k)]
        draw.polygon([(px * S, py * S) for px, py in points], fill=color)
        polygon(draw, points, color, 10)
        color, k = look("controller")
        x, y = NODES["controller"]
        r = 38 * k
        draw.ellipse(((x - r) * S, (y - r) * S, (x + r) * S, (y + r) * S), fill=color)
    return img.resize((size, size), Image.LANCZOS)


def save_ico(app, name):
    # Below 48 px only the app's own shape is left: the triad would not be legible.
    frames = [icon(app, s, small=s <= 32) for s in (16, 24, 32, 48, 64, 128, 256)]
    frames[-1].save(here / "icons" / name, format="ICO", sizes=[f.size for f in frames], append_images=frames[:-1])


(here / "icons").mkdir(exist_ok=True)
(here / "setup").mkdir(exist_ok=True)
save_ico("server", "Upnp.App.MediaServer.ico")
save_ico("player", "Upnp.App.MediaPlayer.ico")
save_ico("controller", "Upnp.App.Controller.ico")
save_ico(None, "setup.ico")
icon("player", 256).save(here / "icons" / "Upnp.App.MediaPlayer.png", optimize=True)
# What UPnP apps show for the devices: the two sizes DLNA asks for.
for app, name in (("server", "Upnp.App.MediaServer"), ("player", "Upnp.App.MediaPlayer")):
    for size in (48, 120):
        icon(app, size).save(here / "icons" / f"{name}-{size}.png", optimize=True)

# The setup writes its own text right of x = 164, so that side of the welcome picture stays white.
dialog = Image.new("RGB", (493, 312), WHITE)
draw = ImageDraw.Draw(dialog)
draw.rectangle((0, 0, 163, 311), fill=BLUE)
draw.rectangle((164, 0, 167, 311), fill=LIME)
for i, app in enumerate(NODES):
    picture = icon(app, 70)
    dialog.paste(picture, (47, 24 + i * 80), picture)
font = ImageFont.truetype("seguisb.ttf", 22)  # Segoe UI Semibold, part of Windows
draw.text((82, 290), "SharpUPnP", font=font, fill=WHITE, anchor="ms")
dialog.save(here / "setup" / "dialog.bmp")

# Head of the other pages: the setup writes its title on the left.
banner = Image.new("RGB", (493, 58), WHITE)
for i, app in enumerate(NODES):
    picture = icon(app, 40)
    banner.paste(picture, (356 + i * 44, 8), picture)
ImageDraw.Draw(banner).rectangle((0, 55, 492, 57), fill=LIME)
banner.save(here / "setup" / "banner.bmp")
