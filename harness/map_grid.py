from dataclasses import dataclass
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

NICE_SPACINGS_METRES = (25, 50, 100, 250, 500, 1000, 2000)
MOST_LINES_ACROSS = 10
LINE_COLOUR = (255, 255, 255, 120)
ORIGIN_LINE_COLOUR = (255, 220, 120, 200)
LABEL_TEXT = (255, 255, 255, 255)
LABEL_BACKING = (20, 24, 22, 190)
TEXT_SIZE_PER_PIXEL = 1 / 64
LINE_WIDTH_PER_PIXEL = 1 / 1024
LABEL_PADDING_PER_TEXT = 0.3


@dataclass(frozen=True)
class GroundArea:
    centre_x: float
    centre_z: float
    width: float

    @property
    def min_x(self) -> float:
        return self.centre_x - self.width / 2

    @property
    def max_x(self) -> float:
        return self.centre_x + self.width / 2

    @property
    def min_z(self) -> float:
        return self.centre_z - self.width / 2

    @property
    def max_z(self) -> float:
        return self.centre_z + self.width / 2


def grid_spacing(width: float) -> int:
    return next((spacing for spacing in NICE_SPACINGS_METRES if width / spacing <= MOST_LINES_ACROSS), NICE_SPACINGS_METRES[-1])


def lines_between(low: float, high: float, spacing: int) -> list[int]:
    first = int(-(-low // spacing)) * spacing
    return list(range(first, int(high) + 1, spacing))


def draw_grid(image_path: Path, area: GroundArea) -> int:
    image = Image.open(image_path).convert("RGBA")
    pixels = image.width
    to_px = lambda x: (x - area.min_x) / area.width * pixels
    to_py = lambda z: (area.max_z - z) / area.width * pixels

    overlay = Image.new("RGBA", image.size, (0, 0, 0, 0))
    pen = ImageDraw.Draw(overlay)
    font = ImageFont.load_default(size=max(12, round(pixels * TEXT_SIZE_PER_PIXEL)))
    line_width = max(1, round(pixels * LINE_WIDTH_PER_PIXEL))
    spacing = grid_spacing(area.width)

    for x in lines_between(area.min_x, area.max_x, spacing):
        colour = ORIGIN_LINE_COLOUR if x == 0 else LINE_COLOUR
        pen.line([(to_px(x), 0), (to_px(x), pixels)], fill=colour, width=line_width * (2 if x == 0 else 1))
    for z in lines_between(area.min_z, area.max_z, spacing):
        colour = ORIGIN_LINE_COLOUR if z == 0 else LINE_COLOUR
        pen.line([(0, to_py(z)), (pixels, to_py(z))], fill=colour, width=line_width * (2 if z == 0 else 1))

    for x in lines_between(area.min_x, area.max_x, spacing):
        label(pen, font, f"x {x}", (to_px(x), 0), anchor="mt", pixels=pixels)
        label(pen, font, f"x {x}", (to_px(x), pixels), anchor="mb", pixels=pixels)
    for z in lines_between(area.min_z, area.max_z, spacing):
        label(pen, font, f"z {z}", (0, to_py(z)), anchor="lm", pixels=pixels)
        label(pen, font, f"z {z}", (pixels, to_py(z)), anchor="rm", pixels=pixels)

    Image.alpha_composite(image, overlay).convert("RGB").save(image_path)
    return spacing


def label(pen: ImageDraw.ImageDraw, font: ImageFont.FreeTypeFont, text: str, at: tuple[float, float], anchor: str, pixels: int) -> None:
    left, top, right, bottom = pen.textbbox(at, text, font=font, anchor=anchor)
    padding = (bottom - top) * LABEL_PADDING_PER_TEXT
    shift_x = max(0, padding - left) - max(0, right + padding - pixels)
    shift_y = max(0, padding - top) - max(0, bottom + padding - pixels)
    box = (left - padding + shift_x, top - padding + shift_y, right + padding + shift_x, bottom + padding + shift_y)
    pen.rounded_rectangle(box, radius=padding, fill=LABEL_BACKING)
    pen.text((at[0] + shift_x, at[1] + shift_y), text, font=font, anchor=anchor, fill=LABEL_TEXT)
