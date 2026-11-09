import math
from dataclasses import dataclass

FIELD_SEPARATOR = "\t"
TOOLTIP_ENTRY_SEPARATOR = "&"
TOOLTIP_KEY_SEPARATOR = "|"
CELL_METRES = 8
TOOLTIP_LINES_SHOWN = ("text", "cost", "upkeep", "pollution", "noisePollution", "info1", "info2", "entertainment", "workplaceCount")
PLACEMENT_WORDS = {
    "Roadside": "next to a road, lined up with it by the game",
    "Shoreline": "on a shore, lined up with it by the game",
    "ShorelineOrGround": "on a shore or on open ground",
    "OnWater": "on water",
    "OnGround": "on open ground",
    "OnSurface": "on any surface",
    "OnTerrain": "on terrain",
    "PathsideOrGround": "next to a path or on open ground",
}


@dataclass(frozen=True)
class BuildingType:
    name: str
    service: str
    unlocked: bool
    width_cells: int
    length_cells: int
    placement: str
    requirement: str
    current: str
    target: str
    tooltip: dict[str, str]

    @property
    def size(self) -> str:
        return f"{self.width_cells} × {self.length_cells} cells"

    @property
    def placed(self) -> str:
        return PLACEMENT_WORDS.get(self.placement, self.placement)

    def value(self, key: str) -> str:
        label, _, value = self.tooltip.get(key, "").partition(": ")
        return value or label


def parse_tooltip(tooltip: str) -> dict[str, str]:
    entries = {}
    for entry in tooltip.split(TOOLTIP_ENTRY_SEPARATOR):
        key, _, value = entry.partition(TOOLTIP_KEY_SEPARATOR)
        if value.strip():
            entries[key] = value.strip()
    return entries


def parse_building_types(rows: list[str], tooltips: list[str]) -> list[BuildingType]:
    types = []
    for row, tooltip in zip(rows, tooltips):
        name, service, unlocked, width, length, placement, requirement, current, target = row.split(FIELD_SEPARATOR)
        types.append(BuildingType(name, service, unlocked == "1", int(width), int(length), placement, requirement, current, target,
                                  parse_tooltip(tooltip)))
    return types


def details(building: BuildingType) -> list[str]:
    lines = [f"{building.name} ({building.service})"]
    for key in TOOLTIP_LINES_SHOWN:
        if key in building.tooltip:
            lines += building.tooltip[key].splitlines()
    lines.append(f"Size: {building.size} ({building.width_cells * CELL_METRES} × {building.length_cells * CELL_METRES} m)")
    lines.append(f"Placed: {building.placed}")
    if not building.unlocked:
        lines.append(f"Locked: unlocks when {building.requirement} ({building.current} / {building.target})")
    return lines


def front_heading(angle_radians: float) -> float:
    return round(-math.degrees(angle_radians)) % 360


def game_rotation(heading: float) -> float:
    return -heading % 360
