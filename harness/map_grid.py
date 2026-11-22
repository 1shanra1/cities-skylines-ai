from dataclasses import dataclass
import io
import os
from pathlib import Path
import time

from PIL import Image, ImageDraw, ImageFont

IMAGE_OPEN_RETRY_DELAYS = (0.04, 0.08, 0.12, 0.2, 0.3, 0.4)


def open_image_ready(image_path: Path, mode: str) -> Image.Image:
    """Open and fully decode an image, retrying briefly across virtiofs host-write lag."""
    last_error: Exception | None = None
    for attempt in range(len(IMAGE_OPEN_RETRY_DELAYS) + 1):
        try:
            raw = image_path.read_bytes()
            if not raw:
                raise OSError("image file is empty")
            with Image.open(io.BytesIO(raw)) as img:
                return img.convert(mode)
        except (OSError, EOFError, SyntaxError) as error:
            last_error = error
            if attempt < len(IMAGE_OPEN_RETRY_DELAYS):
                time.sleep(IMAGE_OPEN_RETRY_DELAYS[attempt])
    assert last_error is not None
    raise last_error


def save_image_atomic(image: Image.Image, image_path: Path) -> None:
    tmp_path = image_path.with_name(f".{image_path.name}.tmp.{os.getpid()}")
    fmt = "PNG" if image_path.suffix.lower() == ".png" else None
    try:
        image.save(tmp_path, format=fmt)
        os.replace(tmp_path, image_path)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass

NICE_SPACINGS_METRES = (25, 50, 100, 250, 500, 1000, 2000)
MOST_LINES_ACROSS = 10
TILE_METRES = 1920

LINE_COLOUR = (255, 255, 255, 120)
OWNED_EDGE_COLOUR = (255, 220, 120, 255)
LABEL_TEXT = (255, 255, 255, 255)
LABEL_BACKING = (20, 24, 22, 190)
VEIL_OVER_TILES = {"owned": (0, 0, 0, 0), "can_buy": (10, 14, 12, 70), "not_yet": (10, 14, 12, 150)}
TILE_CAPTIONS = {"owned": "OWNED", "can_buy": "CAN BUY", "not_yet": ""}

TEXT_SIZE_PER_PIXEL = 1 / 64
LINE_WIDTH_PER_PIXEL = 1 / 1024
LABEL_PADDING_PER_TEXT = 0.3
EDGE_MARGIN_PER_PIXEL = 0.01
LEGEND_LINE_PER_TEXT = 1.6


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

    def contains(self, point: tuple[float, float]) -> bool:
        return self.min_x <= point[0] <= self.max_x and self.min_z <= point[1] <= self.max_z


@dataclass(frozen=True)
class Tile:
    column: int
    row: int
    state: str
    tiles_per_side: int

    @property
    def min_x(self) -> float:
        return (self.column - self.tiles_per_side / 2) * TILE_METRES

    @property
    def min_z(self) -> float:
        return (self.row - self.tiles_per_side / 2) * TILE_METRES

    @property
    def max_x(self) -> float:
        return self.min_x + TILE_METRES

    @property
    def max_z(self) -> float:
        return self.min_z + TILE_METRES


def tiles_from(states: list[str], tiles_per_side: int) -> list[Tile]:
    return [Tile(index % tiles_per_side, index // tiles_per_side, state, tiles_per_side) for index, state in enumerate(states)]


def buildable_area(tiles_per_side: int) -> GroundArea:
    return GroundArea(0.0, 0.0, tiles_per_side * TILE_METRES)


def grid_spacing(width: float) -> int:
    return next((spacing for spacing in NICE_SPACINGS_METRES if width / spacing <= MOST_LINES_ACROSS), NICE_SPACINGS_METRES[-1])


def lines_between(low: float, high: float, spacing: int) -> list[int]:
    first = int(-(-low // spacing)) * spacing
    return list(range(first, int(high) + 1, spacing))


class Overlay:
    def __init__(self, image_path: Path, area: GroundArea):
        self.image_path = image_path
        self.area = area
        self.base = open_image_ready(image_path, "RGBA")
        self.pixels = self.base.width
        self.layer = Image.new("RGBA", self.base.size, (0, 0, 0, 0))
        self.pen = ImageDraw.Draw(self.layer)
        self.font = ImageFont.load_default(size=max(12, round(self.pixels * TEXT_SIZE_PER_PIXEL)))
        self.line_width = max(1, round(self.pixels * LINE_WIDTH_PER_PIXEL))

    def px(self, x: float) -> float:
        return (x - self.area.min_x) / self.area.width * self.pixels

    def py(self, z: float) -> float:
        return (self.area.max_z - z) / self.area.width * self.pixels

    def coordinate_lines(self, xs: list[int], zs: list[int]) -> None:
        xs = [x for x in xs if self.inside_image(self.px(x))]
        zs = [z for z in zs if self.inside_image(self.py(z))]
        for x in xs:
            self.vertical_line(x, LINE_COLOUR)
        for z in zs:
            self.horizontal_line(z, LINE_COLOUR)
        for x in xs:
            self.label(f"x {x}", (self.px(x), 0), "mt")
            self.label(f"x {x}", (self.px(x), self.pixels), "mb")
        for z in zs:
            self.label(f"z {z}", (0, self.py(z)), "lm")
            self.label(f"z {z}", (self.pixels, self.py(z)), "rm")

    def inside_image(self, pixel: float) -> bool:
        margin = self.pixels * EDGE_MARGIN_PER_PIXEL
        return margin < pixel < self.pixels - margin

    def tile(self, tile: Tile) -> None:
        box = (self.px(tile.min_x), self.py(tile.max_z), self.px(tile.max_x), self.py(tile.min_z))
        self.pen.rectangle(box, fill=VEIL_OVER_TILES[tile.state])
        if tile.state == "owned":
            self.pen.rectangle(box, outline=OWNED_EDGE_COLOUR, width=self.line_width * 3)
        caption = TILE_CAPTIONS[tile.state]
        if caption:
            self.label(caption, ((box[0] + box[2]) / 2, (box[1] + box[3]) / 2), "mm")

    def vertical_line(self, x: float, colour: tuple, thick: bool = False) -> None:
        self.pen.line([(self.px(x), 0), (self.px(x), self.pixels)], fill=colour, width=self.line_width * (2 if thick else 1))

    def horizontal_line(self, z: float, colour: tuple, thick: bool = False) -> None:
        self.pen.line([(0, self.py(z)), (self.pixels, self.py(z))], fill=colour, width=self.line_width * (2 if thick else 1))

    def label(self, text: str, at: tuple[float, float], anchor: str) -> None:
        left, top, right, bottom = self.pen.textbbox(at, text, font=self.font, anchor=anchor)
        padding = (bottom - top) * LABEL_PADDING_PER_TEXT
        shift_x = max(0, padding - left) - max(0, right + padding - self.pixels)
        shift_y = max(0, padding - top) - max(0, bottom + padding - self.pixels)
        box = (left - padding + shift_x, top - padding + shift_y, right + padding + shift_x, bottom + padding + shift_y)
        self.pen.rounded_rectangle(box, radius=padding, fill=LABEL_BACKING)
        self.pen.text((at[0] + shift_x, at[1] + shift_y), text, font=self.font, anchor=anchor, fill=LABEL_TEXT)

    def save(self) -> None:
        save_image_atomic(Image.alpha_composite(self.base, self.layer).convert("RGB"), self.image_path)


def draw_grid(image_path: Path, area: GroundArea) -> int:
    spacing = grid_spacing(area.width)
    overlay = Overlay(image_path, area)
    overlay.coordinate_lines(lines_between(area.min_x, area.max_x, spacing), lines_between(area.min_z, area.max_z, spacing))
    overlay.save()
    return spacing


def draw_tiles(image_path: Path, tiles: list[Tile]) -> None:
    tiles_per_side = tiles[0].tiles_per_side
    area = buildable_area(tiles_per_side)
    borders = [round(area.min_x + TILE_METRES * step) for step in range(tiles_per_side + 1)]
    overlay = Overlay(image_path, area)
    for tile in tiles:
        overlay.tile(tile)
    overlay.coordinate_lines(borders, borders)
    overlay.save()


@dataclass(frozen=True)
class LegendSwatch:
    label: str
    colour: tuple[int, int, int]


@dataclass(frozen=True)
class LegendGradient:
    label: str
    low: str
    high: str
    colours: tuple[tuple[int, int, int], ...]
    steps: int = 0


LegendEntry = LegendSwatch | LegendGradient


def append_legend(image_path: Path, entries: list[LegendEntry], title: str = "") -> tuple[int, int]:
    picture = open_image_ready(image_path, "RGB")
    if not entries and not title:
        return picture.size
    font = ImageFont.load_default(size=max(12, round(picture.width * TEXT_SIZE_PER_PIXEL)))
    line_height = round(font.size * LEGEND_LINE_PER_TEXT)
    header_rows = 1 if title else 0
    strip = Image.new("RGB", (picture.width, line_height * (len(entries) + header_rows) + line_height // 2), LABEL_BACKING[:3])
    pen = ImageDraw.Draw(strip)
    if title:
        header_mid = line_height // 4 + line_height // 2
        pen.text((font.size, header_mid), title, font=font, anchor="lm", fill=OWNED_EDGE_COLOUR[:3])
        if entries:
            divider_y = line_height // 4 + line_height
            pen.line([(font.size, divider_y), (picture.width - font.size, divider_y)], fill=(70, 76, 74))
    for row, entry in enumerate(entries):
        top = line_height // 4 + (row + header_rows) * line_height
        mid = top + line_height // 2
        if isinstance(entry, LegendSwatch):
            swatch = font.size
            pen.rectangle((swatch, mid - swatch // 2, swatch * 2, mid + swatch // 2), fill=entry.colour, outline=(180, 180, 180))
            pen.text((swatch * 3, mid), entry.label, font=font, anchor="lm", fill=LABEL_TEXT)
        else:
            draw_gradient_row(pen, font, entry, font.size, mid)
    combined = Image.new("RGB", (picture.width, picture.height + strip.height))
    combined.paste(picture, (0, 0))
    combined.paste(strip, (0, picture.height))
    save_image_atomic(combined, image_path)
    return combined.size


def draw_gradient_row(pen: ImageDraw.ImageDraw, font: ImageFont.FreeTypeFont, entry: LegendGradient, x: int, mid: int) -> None:
    gap = font.size // 2
    if entry.label:
        pen.text((x, mid), f"{entry.label}:", font=font, anchor="lm", fill=LABEL_TEXT)
        x = round(pen.textbbox((x, mid), f"{entry.label}:", font=font, anchor="lm")[2]) + gap * 2
    if entry.low:
        pen.text((x, mid), entry.low, font=font, anchor="lm", fill=LABEL_TEXT)
        x = round(pen.textbbox((x, mid), entry.low, font=font, anchor="lm")[2]) + gap
    bar_width = font.size * 10
    bar_top = mid - font.size // 2
    bar_bottom = mid + font.size // 2
    draw_gradient_bar(pen, x, bar_top, bar_width, bar_bottom, entry.colours, entry.steps)
    x += bar_width + gap
    if entry.high:
        pen.text((x, mid), entry.high, font=font, anchor="lm", fill=LABEL_TEXT)


def draw_gradient_bar(
    pen: ImageDraw.ImageDraw,
    left: int,
    top: int,
    width: int,
    bottom: int,
    colours: tuple[tuple[int, int, int], ...],
    steps: int,
) -> None:
    if steps > 1:
        for index in range(steps):
            x0 = left + round(width * index / steps)
            x1 = left + round(width * (index + 1) / steps)
            pen.rectangle((x0, top, x1, bottom), fill=sample_gradient(colours, index / (steps - 1)))
    else:
        for offset in range(width):
            t = offset / max(1, width - 1)
            pen.line([(left + offset, top), (left + offset, bottom)], fill=sample_gradient(colours, t))
    pen.rectangle((left, top, left + width, bottom), outline=(255, 255, 255))


def sample_gradient(colours: tuple[tuple[int, int, int], ...], t: float) -> tuple[int, int, int]:
    if len(colours) == 1:
        return colours[0]
    scaled = max(0.0, min(1.0, t)) * (len(colours) - 1)
    index = min(int(scaled), len(colours) - 2)
    frac = scaled - index
    a, b = colours[index], colours[index + 1]
    return tuple(round(a[channel] + (b[channel] - a[channel]) * frac) for channel in range(3))
