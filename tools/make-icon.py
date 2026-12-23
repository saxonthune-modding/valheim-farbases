#!/usr/bin/env python3
"""Draws the 256x256 package icon: a base on a far ridge, in flat clay colours, seen through haze.

usage: make-icon.py package/icon.png
"""
import sys

from PIL import Image, ImageDraw, ImageFilter

SIZE = 256
SCALE = 4  # drawn large, then shrunk, for smooth edges
S = SIZE * SCALE

SKY_TOP = (58, 74, 96)
SKY_LOW = (178, 170, 150)
HAZE = (190, 180, 158)
FAR_RIDGE = (118, 120, 118)
RIDGE = (72, 78, 70)
NEAR_GROUND = (36, 42, 36)
CLAY_WALL = (176, 120, 78)
CLAY_ROOF = (120, 70, 46)
CLAY_STONE = (150, 146, 136)


def p(x, y):
    return (x * SCALE, y * SCALE)


def poly(draw, points, colour):
    draw.polygon([p(x, y) for x, y in points], fill=colour)


def mix(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))


def main(out):
    img = Image.new("RGB", (S, S))
    draw = ImageDraw.Draw(img)
    for y in range(S):
        draw.line([(0, y), (S, y)], fill=mix(SKY_TOP, SKY_LOW, min(1, y / (S * 0.62))))

    poly(draw, [(0, 150), (40, 132), (90, 140), (150, 122), (210, 136), (256, 128), (256, 256), (0, 256)], FAR_RIDGE)

    # The base sits on the middle ridge: a palisade, a longhouse, a tower.
    poly(draw, [(0, 178), (60, 160), (110, 150), (170, 154), (226, 168), (256, 172), (256, 256), (0, 256)], RIDGE)
    for x in range(78, 196, 7):
        poly(draw, [(x, 152), (x + 5, 152), (x + 5, 140), (x + 2.5, 136), (x, 140)], CLAY_WALL)
    poly(draw, [(92, 140), (150, 140), (150, 118), (92, 118)], CLAY_WALL)
    poly(draw, [(86, 119), (121, 98), (156, 119)], CLAY_ROOF)
    poly(draw, [(160, 142), (180, 142), (180, 86), (160, 86)], CLAY_STONE)
    poly(draw, [(156, 87), (170, 70), (184, 87)], CLAY_ROOF)

    # Haze lies over everything beyond the near ground, thicker towards the horizon.
    haze = Image.new("RGB", (S, S), HAZE)
    mask = Image.new("L", (S, S))
    mdraw = ImageDraw.Draw(mask)
    for y in range(S):
        mdraw.line([(0, y), (S, y)], fill=round(110 * max(0, 1 - abs(y - 150 * SCALE) / (70 * SCALE))))
    img = Image.composite(haze, img, mask.filter(ImageFilter.GaussianBlur(6 * SCALE)))

    draw = ImageDraw.Draw(img)
    poly(draw, [(0, 214), (70, 200), (140, 208), (200, 196), (256, 204), (256, 256), (0, 256)], NEAR_GROUND)

    img.resize((SIZE, SIZE), Image.LANCZOS).save(out)


if __name__ == "__main__":
    main(sys.argv[1])
