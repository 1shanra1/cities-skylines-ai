import math
from dataclasses import dataclass

FIELD_SEPARATOR = "\t"
CELL_METRES = 8.0
CELLS_DEEP = 4
CELL_OFFSET_TO_FIRST = -3.5
NO_CELL = "-"
UNZONED = "."
UNZONED_CODE = "0"
LETTER_BY_ZONE_CODE = {UNZONED_CODE: UNZONED, "2": "r", "3": "R", "4": "c", "5": "C", "6": "i", "7": "o"}


@dataclass(frozen=True)
class ZoneBlock:
    id: int
    road: int
    x: float
    z: float
    angle: float
    rows: int
    zones: str
    buildings: str

    @property
    def outward(self) -> tuple[float, float]:
        return math.cos(self.angle), math.sin(self.angle)

    @property
    def along(self) -> tuple[float, float]:
        out_x, out_z = self.outward
        return out_z, -out_x

    def cell_centre(self, deep: int, along: int) -> tuple[float, float]:
        out_x, out_z = self.outward
        along_x, along_z = self.along
        deep_metres = (deep + CELL_OFFSET_TO_FIRST) * CELL_METRES
        along_metres = (along + CELL_OFFSET_TO_FIRST) * CELL_METRES
        return self.x + deep_metres * out_x + along_metres * along_x, self.z + deep_metres * out_z + along_metres * along_z

    def cells(self) -> list[tuple[int, int, str, bool]]:
        listed = []
        for index, (code, built) in enumerate(zip(self.zones, self.buildings)):
            along, deep = divmod(index, CELLS_DEEP)
            listed.append((deep, along, code, built == "1"))
        return listed

    def usable_centres(self) -> list[tuple[float, float]]:
        return [self.cell_centre(deep, along) for deep, along, code, _ in self.cells() if code != NO_CELL]

    def cell_string(self) -> str:
        letters = "".join(LETTER_BY_ZONE_CODE.get(code, NO_CELL) for code in self.zones)
        return " ".join(letters[start:start + CELLS_DEEP] for start in range(0, len(letters), CELLS_DEEP))

    def cells_with_buildings(self) -> int:
        return self.buildings.count("1")


def parse_blocks(rows: list[str]) -> list[ZoneBlock]:
    blocks = []
    for row in rows:
        id, road, x, z, angle, rows_along, zones, buildings = row.split(FIELD_SEPARATOR)
        blocks.append(ZoneBlock(int(id), int(road), float(x), float(z), float(angle), int(rows_along), zones, buildings))
    return blocks


def heading(direction: tuple[float, float]) -> float:
    return math.degrees(math.atan2(direction[0], direction[1])) % 360


def snapped_far_corner(start: tuple[float, float], grid: tuple[float, float], requested: tuple[float, float]) -> tuple[float, float]:
    across = (grid[1], -grid[0])
    offset = (requested[0] - start[0], requested[1] - start[1])
    steps_grid = round((offset[0] * grid[0] + offset[1] * grid[1]) / CELL_METRES) * CELL_METRES
    steps_across = round((offset[0] * across[0] + offset[1] * across[1]) / CELL_METRES) * CELL_METRES
    return (start[0] + steps_grid * grid[0] + steps_across * across[0],
            start[1] + steps_grid * grid[1] + steps_across * across[1])
