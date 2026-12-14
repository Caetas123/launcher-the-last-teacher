"""Render launcher art from the original game's arena and sprites using Pillow."""
from argparse import ArgumentParser
from pathlib import Path
from PIL import Image, ImageDraw, ImageEnhance, ImageOps

parser = ArgumentParser(description=__doc__)
parser.add_argument("game_root", type=Path, help="Local checkout of game-the-last-teacher")
args = parser.parse_args()
ROOT = Path(__file__).resolve().parents[1]
ASSETS = args.game_root / "Assets"
DEST = ROOT / "Desktop" / "Media"
DEST.mkdir(parents=True, exist_ok=True)
WIDTH, HEIGHT = 480, 290
NEAREST = Image.Resampling.NEAREST

arena = ImageOps.fit(Image.open(ASSETS / "Sprites/arena2.png").convert("RGB"),
                     (WIDTH, HEIGHT), method=NEAREST, centering=(0.54, 0.62))
arena = ImageEnhance.Brightness(arena).enhance(0.76)
arena = Image.blend(arena, Image.new("RGB", arena.size, "#162448"), 0.12).convert("RGBA")

diego = ASSETS / "Personagens/Diego/Sprites"
jamanta = ASSETS / "Personagens/Jamanta/Sprites"
left_idle = sorted((diego / "Idle").glob("*.png"))
left_attack = sorted((diego / "Basic Attack").glob("*.png"))
right_idle = sorted((jamanta / "Idle").glob("*.png"))
right_attack = sorted((jamanta / "attack basic").glob("*.png"))

def fighter(canvas, path, x, y, mirror=False):
    sprite = Image.open(path).convert("RGBA")
    if mirror:
        sprite = ImageOps.mirror(sprite)
    sprite = sprite.resize((128, 128), NEAREST)
    canvas.alpha_composite(sprite, (x - 64, y - 128))

def hit(canvas, x, y, step, color):
    draw = ImageDraw.Draw(canvas)
    for dx, dy in [(1, -1), (2, 0), (1, 1), (-1, -1), (-1, 1), (0, -2)]:
        end_x, end_y = x + dx * (step + 4), y + dy * (step + 3)
        draw.line((x, y, end_x, end_y), fill=color, width=2)
        draw.rectangle((end_x, end_y, end_x + 2, end_y + 2), fill="#fff3cd")

poses = [
    (left_idle[0], right_idle[0], 160, 320),
    (left_idle[1], right_idle[1], 160, 320),
    (left_idle[0], right_idle[0], 171, 308),
    (left_attack[0], right_idle[1], 181, 300),
    (left_attack[1], right_idle[0], 191, 288),
    (left_attack[2], right_idle[1], 198, 289),
    (left_attack[3], right_idle[0], 198, 295),
    (left_idle[0], right_idle[1], 191, 307),
    (left_idle[1], right_attack[0], 181, 300),
    (left_idle[0], right_attack[1], 181, 290),
    (left_idle[1], right_attack[2], 177, 281),
    (left_idle[0], right_attack[3], 166, 286),
    (left_idle[1], right_idle[0], 161, 303),
    (left_idle[0], right_idle[1], 160, 318),
]

for index, (left, right, x1, x2) in enumerate(poses):
    frame = arena.copy()
    shadows = Image.new("RGBA", frame.size)
    draw = ImageDraw.Draw(shadows)
    for x in (x1, x2):
        draw.ellipse((x-25, 240, x+27, 251), fill=(12, 13, 28, 140))
    frame = Image.alpha_composite(frame, shadows)
    fighter(frame, left, x1, 247)
    fighter(frame, right, x2, 247, mirror=True)
    if index in (5, 6):
        hit(frame, 247, 201, index * 2, "#ffc448")
    if index in (10, 11):
        hit(frame, 226, 199, (index - 7) * 3, "#64e5fa")
    frame.convert("RGB").save(DEST / f"combat-{index:02d}.png", optimize=True)

logo = Image.open(ASSETS / "Sprites/logo_title.png").convert("RGBA")
logo = logo.crop(logo.getbbox())
logo.thumbnail((384, 193), Image.Resampling.LANCZOS)
logo.save(DEST / "logo.png", optimize=True)

icon = Image.new("RGBA", (256, 256), "#18233b")
draw = ImageDraw.Draw(icon)
draw.rectangle((8, 8, 247, 247), outline="#ffcd62", width=9)
sprite = Image.open(left_attack[2]).convert("RGBA").resize((244, 244), NEAREST)
icon.alpha_composite(sprite, (6, 6))
icon.save(DEST / "game.ico", sizes=[(16, 16), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
