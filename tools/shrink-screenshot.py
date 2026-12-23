#!/usr/bin/env python3
"""Saves a screenshot as a 1600-pixel-wide JPEG for the README, small enough to load quickly on a mod page.

usage: shrink-screenshot.py SOURCE.png docs/screenshots/NAME.jpg
"""
import sys

from PIL import Image

WIDTH = 1600

src, dst = sys.argv[1], sys.argv[2]
img = Image.open(src).convert("RGB")
img = img.resize((WIDTH, round(img.height * WIDTH / img.width)), Image.LANCZOS)
img.save(dst, quality=85, optimize=True, progressive=True)
