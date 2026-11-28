#!/usr/bin/env python3
"""Build pulsaricon.ico (and a square PNG) from Resources/Pulsar4xSquare.png.

    python3 tools/make-app-icon.py
"""
from pathlib import Path
from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "Pulsar4X" / "Pulsar4X.Client" / "Resources" / "Pulsar4xSquare.png"
OUT_DIR = SRC.parent
ICO_SIZES = [(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)]


def padded_square(im: Image.Image) -> Image.Image:
    im = im.convert("RGBA")
    side = max(im.size)
    canvas = Image.new("RGBA", (side, side), (0, 0, 0, 255))
    canvas.paste(im, ((side - im.width) // 2, (side - im.height) // 2))
    return canvas


def main():
    if not SRC.is_file():
        raise SystemExit(f"missing source logo: {SRC}")
    square = padded_square(Image.open(SRC))
    png_path = OUT_DIR / "pulsaricon.png"
    square.save(png_path, format="PNG")
    frames = [square.resize(sz, Image.Resampling.LANCZOS) for sz in ICO_SIZES]
    ico_path = OUT_DIR / "pulsaricon.ico"
    frames[-1].save(ico_path, format="ICO", sizes=ICO_SIZES, append_images=frames[:-1])
    print(f"wrote {png_path.relative_to(ROOT)} ({square.size[0]}x{square.size[1]})")
    print(f"wrote {ico_path.relative_to(ROOT)} sizes={', '.join(f'{w}x{h}' for w, h in ICO_SIZES)}")


if __name__ == "__main__":
    main()
