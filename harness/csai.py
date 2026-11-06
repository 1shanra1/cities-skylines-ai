import argparse
import json
import socket
import sys
from pathlib import Path

from network_lines import CONTINUES_OUTSIDE, Line, NetworkGraph, parse_junctions, parse_segments
from map_grid import TILE_METRES, GroundArea, append_legend, buildable_area, draw_grid, draw_tiles, tiles_from
from zone_blocks import LETTER_BY_ZONE_CODE, NO_CELL, UNZONED, UNZONED_CODE, ZoneBlock, heading, parse_blocks, snapped_far_corner

MOD_ADDRESS = ("127.0.0.1", 47800)
CONNECT_TIMEOUT_SECONDS = 10
QUICK_REPLY_TIMEOUT_SECONDS = 10
WAIT_UNTIL_THE_MOD_ANSWERS = None
FIELD_SEPARATOR = "\t"
SNAP_NOTICE_DISTANCE = 0.5
MOST_ITEMS_LISTED = 30
CONTINUES_LABEL = "…"
SCREENSHOT_REPLY_TIMEOUT_SECONDS = 40
STRAIGHT_DOWN = 90.0
DEFAULT_PIXELS = 1536
FACING_POSITIVE_Z = 0.0


class GameError(Exception):
    pass


def send(*fields, reply_timeout: float | None = QUICK_REPLY_TIMEOUT_SECONDS) -> dict:
    request = FIELD_SEPARATOR.join(str(field) for field in fields)
    try:
        with socket.create_connection(MOD_ADDRESS, timeout=CONNECT_TIMEOUT_SECONDS) as connection:
            connection.settimeout(reply_timeout)
            connection.sendall(f"{request}\n".encode())
            reply = read_line(connection)
    except ConnectionRefusedError:
        raise GameError("the game isn't reachable: is a city loaded with the mod enabled?")
    except socket.timeout:
        raise GameError("the game didn't answer in time")

    answer = json.loads(reply)
    if not answer["ok"]:
        raise GameError(answer["error"])
    return answer


def read_line(connection: socket.socket) -> bytes:
    received = b""
    while not received.endswith(b"\n"):
        chunk = connection.recv(65536)
        if not chunk:
            break
        received += chunk
    return received


def format_money(cents: int) -> str:
    return f"₡{cents / 100:,.0f}"


def format_point(x: float, z: float) -> str:
    return f"({x:.1f}, {z:.1f})"


def stats(arguments: argparse.Namespace) -> str:
    answer = send("stats")
    clock_state = "paused" if answer["paused"] else "running"
    return "\n".join([
        f"In-game date: {answer['date']} ({clock_state})",
        f"Population: {answer['population']:,}",
        f"Money: {format_money(answer['money_cents'])}",
    ])


def advance_time(arguments: argparse.Namespace) -> str:
    if arguments.days <= 0:
        raise GameError("days must be greater than 0")
    answer = send("advance_time", arguments.days, reply_timeout=WAIT_UNTIL_THE_MOD_ANSWERS)
    return f"Ran from {answer['start_date']} to {answer['end_date']}. The game is paused."


def build_network(arguments: argparse.Namespace) -> str:
    mode = "preview" if arguments.preview else "build"
    answer = send("build_network", arguments.type, *arguments.start, *arguments.end, mode)
    lines = [network_headline(answer, arguments.preview)]
    for label, requested in (("start", arguments.start), ("end", arguments.end)):
        junction = answer[f"{label}_junction"] if answer["built"] else None
        lines.append(network_end(label.capitalize(), answer[f"{label}_x"], answer[f"{label}_z"], answer[label], requested, junction))
    if answer["errors"]:
        refusal = "The game would refuse it" if arguments.preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(answer['errors'])}")
    if not arguments.preview and not answer["built"]:
        raise GameError("\n".join(lines))
    return "\n".join(lines)


def network_headline(answer: dict, preview: bool) -> str:
    cost = format_money(answer["cost_cents"])
    if preview:
        return f"Preview of {answer['type']}: it would cost {cost}. Nothing was built."
    if answer["built"]:
        return f"Built {answer['type']} for {cost}."
    return f"Did not build {answer['type']}."


def network_end(label: str, x: float, z: float, description: str, requested: list[float], junction: int | None) -> str:
    line = f"{label} {format_point(x, z)} {description}"
    if abs(x - requested[0]) > SNAP_NOTICE_DISTANCE or abs(z - requested[1]) > SNAP_NOTICE_DISTANCE:
        line += f" (snapped from {format_point(*requested)})"
    if junction and f"junction {junction}" not in description:
        line += f"; it is now junction {junction}"
    return line + "."


def capture(image: Path, area: GroundArea, rotation: float, tilt: float, pixels: int, zones: bool = False) -> None:
    send("look", area.centre_x, area.centre_z, area.width, rotation, tilt, pixels, image, "zones" if zones else "plain",
         reply_timeout=SCREENSHOT_REPLY_TIMEOUT_SECONDS)


def look(arguments: argparse.Namespace) -> str:
    image = arguments.out.resolve()
    area = GroundArea(*arguments.centre, arguments.width)
    capture(image, area, rotation=arguments.rotation, tilt=arguments.tilt, pixels=arguments.pixels, zones=arguments.zones)
    lines = [f"Saved {image} ({arguments.pixels} × {arguments.pixels} pixels)."]
    if arguments.tilt == STRAIGHT_DOWN and arguments.rotation == FACING_POSITIVE_Z:
        lines.append(f"It looks straight down on x {area.min_x:.0f} to {area.max_x:.0f} and z {area.min_z:.0f} to {area.max_z:.0f}. Up in the image is +z and right is +x.")
        if not arguments.no_grid:
            spacing = draw_grid(image, area)
            lines.append(f"Grid lines every {spacing} m are labelled with their x or z value at the image edges.")
    else:
        lines.append(f"It looks at ({arguments.centre[0]:.0f}, {arguments.centre[1]:.0f}) facing {facing(arguments.rotation)}, tilted {arguments.tilt:.0f}° down. "
                     f"About {arguments.width:.0f} m of ground fits across the middle. It has no grid, because perspective makes distances uneven.")
    if arguments.zones:
        width, height = append_legend(image, zone_colours())
        lines[0] = f"Saved {image} ({width} × {height} pixels)."
        lines.append(f"It shows the zone grid the way the game draws it while the zoning tool is open. "
                     f"A strip below the map, {height - arguments.pixels} pixels high, shows the colour of each unlocked zone type; unzoned cells have grid lines only.")
    return "\n".join(lines)


def zone_colours() -> list[tuple[str, tuple[int, int, int]]]:
    rows = [row.split(FIELD_SEPARATOR) for row in send("zone_types")["types"]]
    return [(title, tuple(int(colour[i:i + 2], 16) for i in (0, 2, 4)))
            for code, title, is_unlocked, *_, colour in rows if is_unlocked == "1" and code != UNZONED_CODE]


def facing(rotation: float) -> str:
    named = {0: "+z", 90: "+x", 180: "-z", 270: "-x"}
    return named.get(round(rotation) % 360, f"{rotation:.0f}° (0 faces +z, 90 faces +x)")


def map_overview(arguments: argparse.Namespace) -> str:
    image = arguments.out.resolve()
    answer = send("map_tiles")
    tiles = tiles_from(answer["states"], answer["tiles_per_side"])
    area = buildable_area(answer["tiles_per_side"])
    capture(image, area, rotation=FACING_POSITIVE_Z, tilt=STRAIGHT_DOWN, pixels=arguments.pixels)
    draw_tiles(image, tiles)

    owned = [tile for tile in tiles if tile.state == "owned"]
    buyable = [tile for tile in tiles if tile.state == "can_buy"]
    return "\n".join([
        f"Saved {image} ({arguments.pixels} × {arguments.pixels} pixels).",
        f"It looks straight down on the whole buildable area: {answer['tiles_per_side']} × {answer['tiles_per_side']} tiles of {TILE_METRES} m, "
        f"x {area.min_x:.0f} to {area.max_x:.0f} and z {area.min_z:.0f} to {area.max_z:.0f}. Up is +z and right is +x.",
        "Tile borders are labelled with their x or z value at the image edges. You can build only on tiles you own.",
        f"You own {len(owned)} of at most {answer['most_you_can_own']} tiles: {describe_tiles(owned)}.",
        f"You can buy now: {describe_tiles(buyable) or 'none'}. A tile must touch one you own, and more become buyable as the city reaches milestones.",
    ])


def describe_tiles(tiles: list) -> str:
    return "; ".join(f"x {tile.min_x:.0f} to {tile.max_x:.0f}, z {tile.min_z:.0f} to {tile.max_z:.0f}" for tile in tiles)


def network_types(arguments: argparse.Namespace) -> str:
    answer = send("network_types")
    locked = [row.split("\t") for row in answer["locked"]]
    title_width = max((len(title) for title, *_ in locked), default=0) + 2
    requirement_width = max((len(requirement) for _, requirement, *_ in locked), default=0) + 2
    lines = ["unlocked", *(f"  {title}" for title in answer["unlocked"]), "",
             f"  {'locked':<{title_width}}{'unlocks when':<{requirement_width}}progress"]
    for title, requirement, current, target in locked:
        lines.append(f"  {title:<{title_width}}{requirement:<{requirement_width}}{current} / {target}")
    return "\n".join(lines)


def find(arguments: argparse.Namespace) -> str:
    area = GroundArea(*arguments.centre, arguments.width)
    answer = send("find_networks", area.centre_x, area.centre_z, area.width)
    graph = NetworkGraph(parse_segments(answer["segments"]), parse_junctions(answer["junctions"]), arguments.centre)
    found = graph.single_segments() if arguments.segments else graph.lines()
    shown = found[:MOST_ITEMS_LISTED]
    kind = "segments" if arguments.segments else "lines"
    ends = [end for item in shown for end in (item.first, item.last) if end is not CONTINUES_OUTSIDE]
    junctions = [graph.junctions[j] for j in dict.fromkeys(ends)]

    lines = [f"Networks touching x {area.min_x:.0f} to {area.max_x:.0f} and z {area.min_z:.0f} to {area.max_z:.0f}: {len(found)} {kind}."]
    if shown:
        lines += ["", kind, *table(["id", "type", "level", "direction", "lanes", "ends", "length"], [network_row(item) for item in shown])]
        lines += ["", "junctions", *table(["id", "position", "roads"],
                                         [[str(j.id), f"({j.x:.1f}, {j.z:.1f})", str(j.roads)] for j in junctions])]
    if len(found) > len(shown):
        lines += ["", f"Showing the {len(shown)} {kind} nearest the centre; {len(found) - len(shown)} more. Use a smaller --width to see the rest."]
    return "\n".join(lines)


def network_row(item: Line) -> list[str]:
    sample = item.sample
    end_names = [CONTINUES_LABEL if end is CONTINUES_OUTSIDE else str(end) for end in (item.first, item.last)]
    has_lanes = sample.lanes > 0
    direction = ("one-way" if sample.one_way else "two-way") if has_lanes else "-"
    joint = " → " if sample.one_way else " — "
    return [str(item.id), sample.type, sample.level, direction, str(sample.lanes) if has_lanes else "-",
            joint.join(end_names), f"{item.length:.0f} m"]


def zone_types(arguments: argparse.Namespace) -> str:
    rows = [row.split(FIELD_SEPARATOR) for row in send("zone_types")["types"]]
    unlocked = [(code, title) for code, title, is_unlocked, *_ in rows if is_unlocked == "1"]
    locked = [[LETTER_BY_ZONE_CODE[code], title, requirement, f"{current} / {target}"]
              for code, title, is_unlocked, requirement, current, target, _ in rows if is_unlocked == "0"]
    lines = ["unlocked", *(f"  {LETTER_BY_ZONE_CODE[code]}  {title}" for code, title in unlocked)]
    if locked:
        lines += ["", "locked", *table(["", "zone type", "unlocks when", "progress"], locked)]
    return "\n".join(lines)


def zone_titles() -> dict[str, str]:
    return {LETTER_BY_ZONE_CODE[code]: title for code, title, *_ in (row.split(FIELD_SEPARATOR) for row in send("zone_types")["types"])}


def zone_states() -> dict[str, str]:
    titles = {code: title for code, title, *_ in (row.split(FIELD_SEPARATOR) for row in send("zone_types")["types"])}
    return titles | {UNZONED_CODE: "unzoned"}


def zones(arguments: argparse.Namespace) -> str:
    area = GroundArea(*arguments.centre, arguments.width)
    answer = send("zone_blocks", area.centre_x, area.centre_z, area.width)
    found = [block for block in parse_blocks(answer["blocks"]) if any(map(area.contains, block.usable_centres()))]
    found.sort(key=lambda block: min(distance_to(arguments.centre, centre) for centre in block.usable_centres()))
    shown = found[:MOST_ITEMS_LISTED]

    lines = [f"Zone blocks touching x {area.min_x:.0f} to {area.max_x:.0f} and z {area.min_z:.0f} to {area.max_z:.0f}: {len(found)} blocks."]
    if shown:
        lines += ["", *table(["id", "road", "first cell", "along", "outward", "cells", "with buildings"], [zone_block_row(block) for block in shown])]
        lines += ["", cell_legend(shown)]
    if len(found) > len(shown):
        lines += ["", f"Showing the {len(shown)} blocks nearest the centre; {len(found) - len(shown)} more. Use a smaller --width to see the rest."]
    return "\n".join(lines)


def distance_to(centre: list[float], point: tuple[float, float]) -> float:
    return ((centre[0] - point[0]) ** 2 + (centre[1] - point[1]) ** 2) ** 0.5


def zone_block_row(block: ZoneBlock) -> list[str]:
    return [str(block.id), str(block.road), format_point(*block.cell_centre(0, 0)), f"{heading(block.along):.0f}°",
            f"{heading(block.outward):.0f}°", block.cell_string(), str(block.cells_with_buildings())]


def cell_legend(blocks: list[ZoneBlock]) -> str:
    titles = zone_titles()
    used = {letter for block in blocks for letter in block.cell_string() if letter != " "}
    named = [f"{letter} {titles[letter]}" for letter in titles if letter in used and letter != UNZONED]
    named += [f"{symbol} {meaning}" for symbol, meaning in ((UNZONED, "unzoned"), (NO_CELL, "no cell")) if symbol in used]
    return "Cells: " + ", ".join(named)


def zone(arguments: argparse.Namespace) -> str:
    if arguments.fill:
        answer = send("zone", arguments.type, *arguments.fill, *arguments.fill, "fill")
    else:
        answer = send("zone", arguments.type, *arguments.start, *arguments.end, "rectangle")
    start = (answer["start_x"], answer["start_z"])
    lines = [zone_reach(answer, arguments, start)]
    states = zone_states()
    for was, now, count in (change.split(FIELD_SEPARATOR) for change in answer["changes"]):
        lines.append(f"Changed {count} cells from {states[was]} to {states[now]}.")
    if not answer["changes"]:
        lines.append("No cells changed.")
    return "\n".join(lines)


def zone_reach(answer: dict, arguments: argparse.Namespace, start: tuple[float, float]) -> str:
    if arguments.fill:
        if not answer["on_cell"]:
            return f"There is no zone cell at {format_point(*arguments.fill)}."
        return f"Filled as {answer['type']} from the cell at {format_point(*start)}."
    corner = snapped_far_corner(start, (answer["grid_x"], answer["grid_z"]), tuple(arguments.end))
    reach = f"Zoned as {answer['type']} the rectangle of cells from {format_point(*start)} to {format_point(*corner)}"
    if not answer["on_cell"]:
        return reach + f". The start {format_point(*arguments.start)} is not on a zone cell, so the rectangle runs along the x and z axes."
    return reach + ", on the grid of the cell at the start."


def table(headings: list[str], rows: list[list[str]]) -> list[str]:
    widths = [max(len(cell) for cell in column) for column in zip(headings, *rows)]
    return ["  " + "  ".join(cell.ljust(width) for cell, width in zip(row, widths)).rstrip() for row in [headings, *rows]]


FIND_GUIDE = """\
List the roads, pipes, power lines, tracks and junctions in a square area of
the map. It takes the same --centre and --width as csai look, so you can list
exactly what a picture shows.

lines (the default)
  Pieces of the same network that simply continue into each other are joined
  into one line. A line ends wherever three or more pieces meet, the network
  ends, or its type, level, direction or lane count changes. A line is
  followed to its real ends even outside the area, so the same line has the
  same id and length in every search.
  id         the id of the line's lowest-numbered segment
  type       the game's name for it
  level      ground, raised (bridge or elevated) or tunnel
  direction  one-way or two-way; - for networks without traffic lanes
  lanes      traffic lanes in both directions together
  ends       its two end junctions. On a one-way line, A → B means traffic
             moves from A to B; on a two-way line they're joined by —.
             … means the line goes on further than this list follows it.
  length     along the line, in metres

segments (--segments)
  Every piece separately, with its own id, in the same columns. Use these ids
  when you need to act on one piece of a longer line.

junctions
  Every junction named in the ends column, with its position and how many
  pieces of network meet there. A junction where a line simply continues is
  inside the line and not listed; --segments lists every junction.

Anything touching the area is listed, owned or not. At most 30 entries are
shown, nearest the centre first; the output says how many more there are."""


ZONES_GUIDE = """\
List the zone blocks in a square area of the map. It takes the same --centre
and --width as csai look; csai look --zones shows the same cells as a picture.

Roads that allow zoning have blocks of cells along their sides. A cell is an
8 m square. A block is up to 8 cells along the road and 4 cells deep.

  id              the block's id
  road            the road segment it belongs to (an id from csai find --segments)
  first cell      the centre of the block's first cell: the one at the start
                  of the block, next to the road
  along           the direction the block runs along the road, as a heading
                  (0 is +z, 90 is +x, 180 is -z, 270 is -x)
  outward         the direction away from the road
  cells           one group of 4 cells for each step of 8 m along the road,
                  in order. Within a group the first cell is next to the road
                  and the last is 24 m further out.
  with buildings  how many of its cells have a building on them

Each cell is a letter for its zone type (csai zone_types lists them), . for
unzoned, or - where the block has no cell the game lets you zone. A - can be
a place where something else stands or where another block's cell takes the
spot.

Anything touching the area is listed, owned or not, and each block is listed
whole. At most 30 blocks are shown, nearest the centre first."""


ZONE_GUIDE = """\
Zone cells the way the game's zoning tool does: with a rectangle, like
dragging the mouse, or with a fill, like the fill click. csai zones lists the
cells and csai look --zones shows them.

--from X Z --to X Z
  The start snaps to the centre of the nearest cell. The rectangle follows
  that cell's grid in whole cells, to the cell nearest --to, and every cell
  whose centre falls inside it is zoned, whichever block it belongs to.
--fill X Z
  Starting from the cell under the point, it zones the connected cells that
  have the same zone as that cell, on grids lined up with it, up to 256 m
  away along the grid. When the start cell has no building, cells with
  buildings are left out.

The game only changes cells that are unzoned, unless the type is De-Zone. To
change a cell from one zone type to another, zone it as De-Zone first.

The output gives where the zoning started and how many cells changed.

Examples:
  csai zone "<a zone type>" --from 100 -300 --to 140 -260
  csai zone "<a zone type>" --fill 100 -300"""


BUILD_NETWORK_GUIDE = """\
Build one straight piece of road, pipe, power line or other network between two
points, or check it first with --preview.

Each end snaps the way a player's click does:
  - a point on an existing junction joins that junction
  - a point on an existing road joins that road, splitting it into two
  - a point at the edge of the map becomes an outside connection
  - anywhere else, the end stays where you put it
The output gives each end's final position, says what it joined, and notes
when it moved from the point you gave.

Only the two ends join other networks. A piece that crosses another road
partway along is refused, the same as in the game.

The game checks every build. If it refuses, the output gives the game's own
reason, such as a steep slope or a collision.

Example:
  csai build_network "Two-Lane Road" --from 100 -300 --to 300 -300 --preview"""


LOOK_GUIDE = """\
Save a square picture of part of the map as a PNG, then open it to look at it.

Choose what the picture shows:
  --centre X Z     the ground point in the middle of the picture
  --width METRES   how much ground fits across the picture at that point.
                   One map tile is 1920 m; around 200 m shows a junction and
                   the buildings next to it.
  --tilt DEGREES   90 looks straight down (the default). Lower values tip the
                   camera toward the horizon, the way a player tilts it.
  --rotation DEGREES
                   the way the camera faces: 0 faces +z (the default),
                   90 faces +x, 180 faces -z, 270 faces -x.

Straight-down pictures facing +z have up = +z and right = +x, and carry a grid
labelled with world coordinates, so you can read positions off them. Any other
angle has no grid, because perspective makes distances uneven.

Examples:
  csai look --centre 0 0 --width 1920
  csai look --centre 400 -150 --width 200
  csai look --centre 400 -150 --width 300 --tilt 40 --rotation 90"""


def parse_arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser(prog="csai", description="Play Cities: Skylines.")
    commands = parser.add_subparsers(dest="command", required=True)

    commands.add_parser("stats", help="in-game date, population and money").set_defaults(handler=stats)

    advance = commands.add_parser("advance_time", help="let game time pass, then pause again")
    advance.add_argument("days", type=float, help="game days to run, for example 7")
    advance.set_defaults(handler=advance_time)

    lookup = commands.add_parser("find", help="list the networks and junctions in an area",
                                 description=FIND_GUIDE, formatter_class=argparse.RawDescriptionHelpFormatter)
    lookup.add_argument("--centre", nargs=2, type=float, metavar=("X", "Z"), default=[0.0, 0.0], help="centre of the area")
    lookup.add_argument("--width", type=float, default=1920.0, metavar="METRES", help="width of the square area, in metres")
    lookup.add_argument("--segments", action="store_true", help="list every segment instead of joined lines")
    lookup.set_defaults(handler=find)

    overview = commands.add_parser("map", help="save a picture of the whole buildable area with your tiles marked")
    overview.add_argument("--pixels", type=int, default=DEFAULT_PIXELS, help="picture width and height in pixels")
    overview.add_argument("--out", type=Path, default=Path("map.png"), help="where to save the PNG")
    overview.set_defaults(handler=map_overview)

    commands.add_parser("network_types", help="list the roads, pipes and other networks, unlocked and locked").set_defaults(handler=network_types)

    network = commands.add_parser("build_network", help="build one straight road, pipe, power line or other network",
                                  description=BUILD_NETWORK_GUIDE, formatter_class=argparse.RawDescriptionHelpFormatter)
    network.add_argument("type", help="the network's name as the game shows it, for example 'Two-Lane Road'. csai network_types lists them")
    network.add_argument("--from", dest="start", nargs=2, type=float, metavar=("X", "Z"), required=True, help="start point in world coordinates")
    network.add_argument("--to", dest="end", nargs=2, type=float, metavar=("X", "Z"), required=True, help="end point in world coordinates")
    network.add_argument("--preview", action="store_true", help="report cost and problems without building")
    network.set_defaults(handler=build_network)

    view = commands.add_parser("look", help="save a picture of part of the map, from straight above or at an angle",
                               description=LOOK_GUIDE, formatter_class=argparse.RawDescriptionHelpFormatter)
    view.add_argument("--centre", nargs=2, type=float, metavar=("X", "Z"), default=[0.0, 0.0], help="ground point in the middle of the picture")
    view.add_argument("--width", type=float, default=1920.0, metavar="METRES", help="ground across the picture, in metres")
    view.add_argument("--tilt", type=float, default=STRAIGHT_DOWN, metavar="DEGREES", help="90 is straight down")
    view.add_argument("--rotation", type=float, default=FACING_POSITIVE_Z, metavar="DEGREES", help="0 faces +z, 90 faces +x")
    view.add_argument("--pixels", type=int, default=DEFAULT_PIXELS, help="picture width and height in pixels")
    view.add_argument("--out", type=Path, default=Path("look.png"), help="where to save the PNG")
    view.add_argument("--no-grid", action="store_true", help="leave out the coordinate grid")
    view.add_argument("--zones", action="store_true", help="show the zone grid, as the game does while zoning")
    view.set_defaults(handler=look)

    commands.add_parser("zone_types", help="list the zone types, unlocked and locked").set_defaults(handler=zone_types)

    blocks = commands.add_parser("zones", help="list the zone blocks and their cells in an area",
                                 description=ZONES_GUIDE, formatter_class=argparse.RawDescriptionHelpFormatter)
    blocks.add_argument("--centre", nargs=2, type=float, metavar=("X", "Z"), default=[0.0, 0.0], help="centre of the area")
    blocks.add_argument("--width", type=float, default=1920.0, metavar="METRES", help="width of the square area, in metres")
    blocks.set_defaults(handler=zones)

    zoning = commands.add_parser("zone", help="zone cells with a rectangle or a fill",
                                 description=ZONE_GUIDE, formatter_class=argparse.RawDescriptionHelpFormatter)
    zoning.add_argument("type", help="the zone type's name as the game shows it. csai zone_types lists them")
    zoning.add_argument("--from", dest="start", nargs=2, type=float, metavar=("X", "Z"), help="where the rectangle starts")
    zoning.add_argument("--to", dest="end", nargs=2, type=float, metavar=("X", "Z"), help="where the rectangle ends")
    zoning.add_argument("--fill", nargs=2, type=float, metavar=("X", "Z"), help="fill from the cell at this point")
    zoning.set_defaults(handler=zone)

    arguments = parser.parse_args()
    if arguments.command == "zone" and bool(arguments.fill) == bool(arguments.start or arguments.end):
        parser.error("zone takes either --from and --to, or --fill")
    if arguments.command == "zone" and not arguments.fill and not (arguments.start and arguments.end):
        parser.error("a rectangle needs both --from and --to")
    return arguments


def main() -> int:
    arguments = parse_arguments()
    try:
        print(arguments.handler(arguments))
    except GameError as error:
        print(f"Error: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
