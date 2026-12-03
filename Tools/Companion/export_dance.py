"""Register the Game poses to the neutral List artwork for MajMusic's desktop companion.

Run: python Tools/Companion/export_dance.py path/to/MajdataPlay
Requires Pillow and numpy. Use the same List poster that ships with the app.
"""
import argparse
from pathlib import Path

import numpy as np
from PIL import Image


FRAME_SIDE = 256
MASK_SIDE = 48
POSES = ('idle', 'left1', 'right1')
# Eye centers measured on the two original neutral drawings, in image-edge coordinates.
LIST_EYE_LINE = 78.5 / 160
GAME_EYE_LINE = 767.5 / 1500


def landmarks(image):
    """Visible body height, standing horizontal anchor and floor in pixel-edge coordinates."""
    silhouette = np.asarray(image.getchannel('A')) >= 128
    rows = np.flatnonzero(silhouette.any(axis=1))
    floor = int(rows[-1]) + 1
    height = floor - int(rows[0])
    shoe_rows = max(1, round(height * .045))
    shoes = np.flatnonzero(silhouette[floor - shoe_rows:floor].any(axis=0))
    center = (int(shoes[0]) + int(shoes[-1]) + 1) / 2
    return height, center, floor


def hit_mask(image):
    alpha = image.getchannel('A').resize((MASK_SIDE, MASK_SIDE), Image.Resampling.BOX)
    return np.packbits(np.asarray(alpha) >= 72, bitorder='little').tobytes()


def registered_frame(image, left, top, scale, head, eye, sole, eye_offset):
    """Move the neutral eye line gently, with fixed head and sole and no change in tilt."""
    supersample = 3
    side = FRAME_SIDE * supersample
    right = left + FRAME_SIDE / scale

    def source_y(row):
        y = row / supersample
        proximity = (y - head) / (eye - head) if y < eye else (sole - y) / (sole - eye)
        t = min(1., max(0., proximity))
        return top + (y + eye_offset * t * t * (3 - 2 * t)) / scale

    bands = []
    for y in range(0, side, 16):
        end = min(y + 16, side)
        a, b = source_y(y), source_y(end)
        bands.append(((0, y, side, end), (left, a, left, b, right, b, right, a)))
    registered = image.transform((side, side), Image.Transform.MESH, bands, Image.Resampling.BICUBIC)
    return registered.resize((FRAME_SIDE, FRAME_SIDE), Image.Resampling.LANCZOS)


def export(source, assets):
    with Image.open(assets / 'list-still.png') as poster:
        height, center, floor = landmarks(poster)
        masks = bytearray(hit_mask(poster))
        target_height = FRAME_SIDE * height / poster.height
        target_center = FRAME_SIDE * center / poster.width
        target_floor = FRAME_SIDE * floor / poster.height

    with Image.open(source / 'idle.png') as neutral:
        neutral_height, neutral_center, neutral_floor = landmarks(neutral)
        neutral_eye = GAME_EYE_LINE * neutral.height
    scale = target_height / neutral_height
    left = neutral_center - target_center / scale
    target_eye = LIST_EYE_LINE * FRAME_SIDE
    eye_offset = target_floor + (neutral_eye - neutral_floor) * scale - target_eye
    strip = Image.new('RGBA', (FRAME_SIDE * len(POSES), FRAME_SIDE))
    for index, name in enumerate(POSES):
        with Image.open(source / (name + '.png')) as original:
            image = original.convert('RGBA')
        # One scale and horizontal origin preserve the drawn lean. Each planted shoe meets the common floor.
        _, _, sole = landmarks(image)
        top = sole - target_floor / scale
        frame = registered_frame(image, left, top, scale, target_floor - target_height, target_eye, target_floor, eye_offset)
        strip.paste(frame, (index * FRAME_SIDE, 0))
        masks.extend(hit_mask(frame))
    strip.save(assets / 'game-dance.webp', lossless=True, method=6)
    (assets / 'sprite-masks.bin').write_bytes(masks)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('unity_checkout', type=Path)
    parser.add_argument('--assets', type=Path, default=Path(__file__).resolve().parents[2] / 'MajMusic.Presentation/Assets/Xxlb')
    args = parser.parse_args()
    export(args.unity_checkout / 'Assets/Sprites/xxlb_dance', args.assets)
