import argparse
import json
import socket
import sys
from pathlib import Path

from map_grid import TILE_METRES, GroundArea, buildable_area, draw_grid, draw_tiles, tiles_from

MOD_ADDRESS = ("127.0.0.1", 47800)
CONNECT_TIMEOUT_SECONDS = 10
QUICK_REPLY_TIMEOUT_SECONDS = 10
WAIT_UNTIL_THE_MOD_ANSWERS = None
FIELD_SEPARATOR = "\t"
SNAP_NOTICE_DISTANCE = 0.5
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
    if junction:
        line += f"; it is now junction {junction}"
    return line + "."


def capture(image: Path, area: GroundArea, rotation: float, tilt: float, pixels: int) -> None:
    send("look", area.centre_x, area.centre_z, area.width, rotation, tilt, pixels, image, reply_timeout=SCREENSHOT_REPLY_TIMEOUT_SECONDS)


def look(arguments: argparse.Namespace) -> str:
    image = arguments.out.resolve()
    area = GroundArea(*arguments.centre, arguments.width)
    capture(image, area, rotation=arguments.rotation, tilt=arguments.tilt, pixels=arguments.pixels)
    lines = [f"Saved {image} ({arguments.pixels} × {arguments.pixels} pixels)."]
    if arguments.tilt == STRAIGHT_DOWN and arguments.rotation == FACING_POSITIVE_Z:
        lines.append(f"It looks straight down on x {area.min_x:.0f} to {area.max_x:.0f} and z {area.min_z:.0f} to {area.max_z:.0f}. Up in the image is +z and right is +x.")
        if not arguments.no_grid:
            spacing = draw_grid(image, area)
            lines.append(f"Grid lines every {spacing} m are labelled with their x or z value at the image edges; x 0 and z 0 are drawn thicker.")
    else:
        lines.append(f"It looks at ({arguments.centre[0]:.0f}, {arguments.centre[1]:.0f}) facing {facing(arguments.rotation)}, tilted {arguments.tilt:.0f}° down. "
                     f"About {arguments.width:.0f} m of ground fits across the middle. It has no grid, because perspective makes distances uneven.")
    return "\n".join(lines)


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
        "Use csai look to see any part up close.",
    ])


def describe_tiles(tiles: list) -> str:
    return "; ".join(f"x {tile.min_x:.0f} to {tile.max_x:.0f}, z {tile.min_z:.0f} to {tile.max_z:.0f}" for tile in tiles)


def network_types(arguments: argparse.Namespace) -> str:
    answer = send("network_types")
    return "Unlocked networks you can build: " + ", ".join(answer["unlocked"]) + "."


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

    overview = commands.add_parser("map", help="save a picture of the whole buildable area with your tiles marked")
    overview.add_argument("--pixels", type=int, default=DEFAULT_PIXELS, help="picture width and height in pixels")
    overview.add_argument("--out", type=Path, default=Path("map.png"), help="where to save the PNG")
    overview.set_defaults(handler=map_overview)

    commands.add_parser("network_types", help="list the roads, pipes and other networks you can build now").set_defaults(handler=network_types)

    network = commands.add_parser("build_network", help="build one straight road, pipe, power line or other network")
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
    view.set_defaults(handler=look)

    return parser.parse_args()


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
