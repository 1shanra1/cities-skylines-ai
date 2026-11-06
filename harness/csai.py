import argparse
import json
import socket
import sys

MOD_ADDRESS = ("127.0.0.1", 47800)
CONNECT_TIMEOUT_SECONDS = 10
QUICK_REPLY_TIMEOUT_SECONDS = 10
WAIT_UNTIL_THE_MOD_ANSWERS = None
FIELD_SEPARATOR = "\t"
SNAP_NOTICE_DISTANCE = 0.5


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
        f"Date: {answer['date']} ({clock_state})",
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


def parse_arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser(prog="csai", description="Play Cities: Skylines.")
    commands = parser.add_subparsers(dest="command", required=True)

    commands.add_parser("stats", help="date, population and money").set_defaults(handler=stats)

    advance = commands.add_parser("advance_time", help="let game time pass, then pause again")
    advance.add_argument("days", type=float, help="game days to run, for example 7")
    advance.set_defaults(handler=advance_time)

    network = commands.add_parser("build_network", help="build one straight road, pipe, power line or other network")
    network.add_argument("type", help="the network's name as the game shows it, for example 'Two-Lane Road'")
    network.add_argument("--from", dest="start", nargs=2, type=float, metavar=("X", "Z"), required=True, help="start point in world coordinates")
    network.add_argument("--to", dest="end", nargs=2, type=float, metavar=("X", "Z"), required=True, help="end point in world coordinates")
    network.add_argument("--preview", action="store_true", help="report cost and problems without building")
    network.set_defaults(handler=build_network)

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
