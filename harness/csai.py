import argparse
import json
import os
import socket
import sys
from pathlib import Path

from build_menu import BuildingType, details, front_heading, game_rotation, parse_building_types
from cli import FACING_POSITIVE_Z, STRAIGHT_DOWN, parse_arguments
from collisions import collision_lines
from districts import (
    DEFAULT_BRUSH_RADIUS,
    format_districts,
    format_erase_district,
    format_paint_district,
    format_policies,
    format_rename_district,
    format_set_policy,
    format_set_specialization,
)
from economy import format_cents, format_economy, format_signed_whole
from history import MAX_HISTORY_POINTS, format_history
from inspect_object import format_inspect
from terrain import (
    DEFAULT_REMOVE_TREE_RADIUS,
    DEFAULT_SOFTEN_PASSES,
    DEFAULT_TERRAIN_AREA_WIDTH,
    DEFAULT_TERRAFORM_RADIUS,
    DEFAULT_TREE_SPACING,
    SOIL_MODES,
    format_plant_trees,
    format_remove_trees,
    format_terrain,
    format_terraform,
    format_tree_types,
)
from map_grid import (
    TILE_METRES,
    GroundArea,
    LegendEntry,
    LegendGradient,
    LegendSwatch,
    append_legend,
    buildable_area,
    draw_grid,
    draw_tiles,
    tiles_from,
)
from network_lines import CONTINUES_OUTSIDE, Line, NetworkGraph, parse_junctions, parse_segments
from problems import STATE_FOLDER_VARIABLE, changes, full_list, last_reported, parse_problems, remember
from zone_blocks import LETTER_BY_ZONE_CODE, NO_CELL, UNZONED, UNZONED_CODE, ZoneBlock, heading, parse_blocks, snapped_far_corner

MOD_HOST_VARIABLE = "CSAI_HOST"
MOD_PORT_VARIABLE = "CSAI_PORT"
DEFAULT_MOD_HOST = "127.0.0.1"
DEFAULT_MOD_PORT = 47800
CONNECT_TIMEOUT_SECONDS = 10
QUICK_REPLY_TIMEOUT_SECONDS = 10
WAIT_UNTIL_THE_MOD_ANSWERS = None
FIELD_SEPARATOR = "\t"
SNAP_NOTICE_DISTANCE = 0.5
MOST_ITEMS_LISTED = 30
CONTINUES_LABEL = "…"
SCREENSHOT_REPLY_TIMEOUT_SECONDS = 40
BAILOUT_FILE = "bailout.json"
PLAIN = "plain"
ZONES = "zones"


class GameError(Exception):
    def __init__(self, message: str, details: dict | None = None):
        super().__init__(message)
        self.details = details or {}


def mod_address() -> tuple[str, int]:
    return (
        os.environ.get(MOD_HOST_VARIABLE, DEFAULT_MOD_HOST),
        int(os.environ.get(MOD_PORT_VARIABLE, DEFAULT_MOD_PORT)),
    )


def send(*fields, reply_timeout: float | None = QUICK_REPLY_TIMEOUT_SECONDS) -> dict:
    request = FIELD_SEPARATOR.join(str(field) for field in fields)
    try:
        with socket.create_connection(mod_address(), timeout=CONNECT_TIMEOUT_SECONDS) as connection:
            connection.settimeout(reply_timeout)
            connection.sendall(f"{request}\n".encode())
            reply = read_line(connection)
    except ConnectionRefusedError:
        raise GameError("the game isn't reachable: is a city loaded with the mod enabled?")
    except (BrokenPipeError, ConnectionResetError):
        raise GameError("the game closed the connection before answering")
    except socket.timeout:
        raise GameError("the game didn't answer in time")

    if not reply.strip():
        raise GameError("the game closed the connection without answering")
    answer = json.loads(reply)
    if not answer["ok"]:
        raise GameError(answer["error"], answer)
    return answer


def read_line(connection: socket.socket) -> bytes:
    received = b""
    while not received.endswith(b"\n"):
        chunk = connection.recv(65536)
        if not chunk:
            break
        received += chunk
    return received


UNLIMITED_MONEY_THRESHOLD_CENTS = 10**15


def format_money(cents: int) -> str:
    if cents >= UNLIMITED_MONEY_THRESHOLD_CENTS:
        return "Unlimited"
    amount = round(cents / 100)
    return f"-₡{abs(amount):,}" if amount < 0 else f"₡{amount:,}"


def format_point(x: float, z: float) -> str:
    return f"({x:.1f}, {z:.1f})"


def format_elevation(metres: float) -> str:
    rounded = round(metres)
    if abs(metres - rounded) < 0.05:
        if rounded > 0:
            return f"+{rounded} m"
        if rounded < 0:
            return f"{rounded} m"
        return "0 m"
    return f"{metres:+.1f} m" if metres > 0 else f"{metres:.1f} m"


def bailout_file() -> Path | None:
    folder = os.environ.get(STATE_FOLDER_VARIABLE)
    return Path(folder) / BAILOUT_FILE if folder else None


def bailout_record() -> dict | None:
    path = bailout_file()
    if path and path.exists():
        return json.loads(path.read_text())
    return None


def record_bailout(answer: dict) -> None:
    path = bailout_file()
    if not path:
        return
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps({
        "date": answer["end_date"],
        "population": answer["population"],
        "money_cents": answer["money_cents"],
    }))


def stats(arguments: argparse.Namespace) -> str:
    answer = send("stats")
    clock_state = "paused" if answer["paused"] else "running"
    return "\n".join([
        f"In-game date: {answer['date']} ({clock_state})",
        f"Population: {answer['population']:,}",
        f"Money: {format_money(answer['money_cents'])}",
        f"Cashflow: {format_signed_whole(answer['cash_delta_cents'])}/week",
    ])


def advance_time(arguments: argparse.Namespace) -> str:
    if arguments.days <= 0:
        raise GameError("days must be greater than 0")
    unlocked_before = everything_unlocked()
    try:
        answer = send("advance_time", arguments.days, reply_timeout=WAIT_UNTIL_THE_MOD_ANSWERS)
    except GameError as stall:
        raise GameError("\n".join([str(stall), *milestone_notes(stall.details.get("milestones", []), unlocked_before,
                                                                 stall.details.get("milestone_popups_closed", 0))]))
    notes = milestone_notes(answer["milestones"], unlocked_before, answer["milestone_popups_closed"])
    if answer.get("bailout"):
        record_bailout(answer)
        lines = [
            f"Ran from {answer['start_date']} to {answer['end_date']}.",
            f"The game offered a bailout (money: {format_money(answer['money_cents'])}, population: {answer['population']:,}).",
            "The run has ended — no bailout is accepted.",
        ]
        raise GameError("\n".join(lines + notes))
    lines = [f"Ran from {answer['start_date']} to {answer['end_date']}. The game is paused."]
    return "\n".join(lines + notes)


def everything_unlocked() -> dict[str, set[str]]:
    menu = send("building_types")
    buildings = parse_building_types(menu["types"], menu["tooltips"])
    tiles = send("map_tiles")["states"]
    unlocked = {
        "buildings": {building.name for building in buildings if building.unlocked},
        "networks": set(send("network_types")["unlocked"]),
        "zone types": {title for code, title, unlocked, *_ in (row.split(FIELD_SEPARATOR) for row in send("zone_types")["types"]) if unlocked == "1"},
        "tiles you can buy": {str(index) for index, state in enumerate(tiles) if state == "can_buy"},
        "policies": set(),
        "industrial specializations": set(),
    }
    try:
        pol = send("policies", "", "")
    except GameError:
        pol = {}
    for row in pol.get("policies") or []:
        parts = row.split(FIELD_SEPARATOR)
        if len(parts) >= 5 and parts[4] == "1":
            unlocked["policies"].add(parts[2])
    for row in pol.get("specializations") or []:
        parts = row.split(FIELD_SEPARATOR)
        if len(parts) >= 4 and parts[3] == "1":
            unlocked["industrial specializations"].add(parts[1])
    return unlocked


def milestone_notes(milestones: list[str], unlocked_before: dict[str, set[str]], popups_closed: int) -> list[str]:
    unlocked_after = everything_unlocked()
    notes = []
    features: list[str] = []
    services: list[str] = []
    for row in milestones:
        name, reward, *extra = row.split(FIELD_SEPARATOR)
        closed = " The game closed its milestone pop-up and kept running." if popups_closed else ""
        notes.append(f"MILESTONE UNLOCKED: {name}. Reward: {format_money(int(reward) * 100)}.{closed}")
        if len(extra) >= 2:
            features.extend(item for item in extra[0].split("|") if item and item not in features)
            services.extend(item for item in extra[1].split("|") if item and item not in services)
    newly = []
    if features:
        newly.append(f"features: {', '.join(features)}")
    if services:
        newly.append(f"services: {', '.join(services)}")
    newly += [f"{kind}: {', '.join(sorted(unlocked_after[kind] - unlocked_before[kind]))}"
              for kind in unlocked_after if kind != "tiles you can buy" and unlocked_after[kind] - unlocked_before[kind]]
    if milestones or newly:
        notes.append("Now unlocked: " + ("; ".join(newly) if newly else "nothing new") + ".")
    buyable_before, buyable_after = len(unlocked_before["tiles you can buy"]), len(unlocked_after["tiles you can buy"])
    if buyable_after != buyable_before:
        notes.append(f"Tiles you can buy: {buyable_after} (was {buyable_before}).")
    return notes


def build_network(arguments: argparse.Namespace) -> str:
    mode = "preview" if arguments.preview else "build"
    if arguments.elevation is not None:
        start_elev = end_elev = arguments.elevation
    else:
        start_elev = arguments.start_elevation if arguments.start_elevation is not None else 0.0
        end_elev = arguments.end_elevation if arguments.end_elevation is not None else 0.0
    bend = [str(arguments.bend[0]), str(arguments.bend[1])] if arguments.bend else ["", ""]
    image = arguments.out.resolve() if arguments.out else None
    out_fields = [
        str(image) if image else "",
        "" if arguments.tilt is None else str(arguments.tilt),
        "" if arguments.rotation is None else str(arguments.rotation),
        str(arguments.pixels) if image else "",
        arguments.zoning or "",
    ]
    timeout = SCREENSHOT_REPLY_TIMEOUT_SECONDS if image else QUICK_REPLY_TIMEOUT_SECONDS
    answer = send(
        "build_network",
        arguments.type,
        *arguments.start,
        *arguments.end,
        start_elev,
        end_elev,
        mode,
        *bend,
        *out_fields,
        reply_timeout=timeout,
    )
    lines = [network_headline(answer, arguments.preview)]
    show_elevation = (
        arguments.elevation is not None
        or arguments.start_elevation is not None
        or arguments.end_elevation is not None
        or abs(answer["start_elevation"]) > SNAP_NOTICE_DISTANCE
        or abs(answer["end_elevation"]) > SNAP_NOTICE_DISTANCE
    )
    for label, requested, req_elev in (("start", arguments.start, start_elev), ("end", arguments.end, end_elev)):
        junction = answer[f"{label}_junction"] if answer["built"] else None
        lines.append(network_end(
            label.capitalize(),
            answer[f"{label}_x"],
            answer[f"{label}_z"],
            answer[f"{label}_elevation"],
            answer[label],
            requested,
            req_elev,
            show_elevation,
            junction,
        ))
    if answer.get("curved"):
        lines.append(f"Bend corner: {format_point(answer['bend_x'], answer['bend_z'])}.")
    if answer.get("zoning"):
        lines.append(f"Roadside zoning: {answer['zoning']}.")
    if answer.get("estimate"):
        lines.append(answer["estimate"])
    if answer["errors"]:
        refusal = "The game would refuse it" if arguments.preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(answer['errors'])}")
    lines += collision_lines(answer["collisions"], arguments.preview, refused=bool(answer["errors"]))
    if image:
        lines += network_preview_image_lines(image, answer)
    if not arguments.preview and not answer["built"]:
        raise GameError("\n".join(lines))
    return "\n".join(lines)


def network_preview_image_lines(image: Path, answer: dict) -> list[str]:
    pixels = answer["preview_pixels"]
    area = GroundArea(answer["preview_centre_x"], answer["preview_centre_z"], answer["preview_width"])
    tilt = answer["preview_tilt"]
    rotation = answer["preview_rotation"]
    lines = [f"Saved {image} ({pixels} × {pixels} pixels)."]
    if abs(tilt - STRAIGHT_DOWN) < 1e-3 and abs(rotation - FACING_POSITIVE_Z) < 1e-3:
        lines.append(f"It looks straight down on x {area.min_x:.0f} to {area.max_x:.0f} and z {area.min_z:.0f} to {area.max_z:.0f}. Up in the image is +z and right is +x.")
        spacing = draw_grid(image, area)
        lines.append(f"Grid lines every {spacing} m are labelled with their x or z value at the image edges.")
    else:
        lines.append(
            f"It looks at ({area.centre_x:.0f}, {area.centre_z:.0f}) facing {facing(rotation)}, tilted {tilt:.0f}° down. "
            f"About {area.width:.0f} m of ground fits across the middle."
        )
    info_mode = answer.get("preview_info_mode") or ""
    valid_colour = "green" if info_mode else "blue"
    overlay_note = f"The game's native 3D preview overlay is shown ({valid_colour} valid, red blocked, orange demolished)."
    if info_mode == "Underground":
        overlay_note += " Underground view is active."
    elif info_mode:
        overlay_note += f" {info_mode} view is active."
    lines.append(overlay_note)
    return lines


def upgrade_network(arguments: argparse.Namespace) -> str:
    mode = "preview" if arguments.preview else "upgrade"
    image = arguments.out.resolve() if arguments.out else None
    out_fields = [
        str(image) if image else "",
        "" if arguments.tilt is None else str(arguments.tilt),
        "" if arguments.rotation is None else str(arguments.rotation),
        str(arguments.pixels) if image else "",
        arguments.zoning or "",
    ]
    timeout = SCREENSHOT_REPLY_TIMEOUT_SECONDS if image else QUICK_REPLY_TIMEOUT_SECONDS
    if arguments.at:
        layer = arguments.layer or "surface"
        answer = send("upgrade_network_at", arguments.type, *arguments.at, layer, mode, *out_fields, reply_timeout=timeout)
    elif arguments.line is not None:
        answer = send("upgrade_network_id", arguments.type, arguments.line, "line", mode, *out_fields, reply_timeout=timeout)
    else:
        answer = send("upgrade_network_id", arguments.type, arguments.segment, "segment", mode, *out_fields, reply_timeout=timeout)

    if not answer["found"]:
        if arguments.at:
            layer = arguments.layer or "surface"
            where = format_point(*arguments.at)
            msg = f"No network segment found at {where}." if layer == "surface" else f"No network segment found at {where} on the {layer} layer."
        else:
            seg_id = arguments.line if arguments.line is not None else arguments.segment
            msg = f"There is no network segment {seg_id}."
        raise GameError(msg)

    lines = [upgrade_headline(answer, arguments.preview)]
    if answer.get("zoning"):
        lines.append(f"Roadside zoning: {answer['zoning']}.")
    if answer["one_way"] and answer["flow_start"] and answer["flow_end"]:
        verb = "Would flow" if arguments.preview else "One-way flow"
        lines.append(f"{verb}: junction {answer['flow_start']} → junction {answer['flow_end']}.")
    if answer["errors"]:
        refusal = "The game would refuse it" if arguments.preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(answer['errors'])}")
    lines += collision_lines(answer["collisions"], arguments.preview, refused=bool(answer["errors"]))
    if image and answer.get("preview_path"):
        lines += network_preview_image_lines(image, answer)
    if not arguments.preview and not answer["upgraded"]:
        raise GameError("\n".join(lines))
    return "\n".join(lines)


def upgrade_headline(answer: dict, preview: bool) -> str:
    cost = format_money(answer["cost_cents"])
    old_ids = answer["old_segments"]
    new_ids = answer["new_segments"]
    street = answer["street"]
    change = f"{answer['old_type']} → {answer['new_type']}"
    if len(old_ids) == 1:
        if answer["upgraded"] and len(new_ids) == 1:
            scope = f"segment {old_ids[0]} → {new_ids[0]}"
        else:
            scope = f"segment {old_ids[0]}"
    else:
        if answer["upgraded"] and new_ids:
            scope = f"{len(old_ids)} segments: {', '.join(map(str, old_ids))} → {', '.join(map(str, new_ids))}"
        else:
            scope = f"line of {len(old_ids)} segments ({', '.join(map(str, old_ids))})"
    if preview:
        return f"Preview of upgrading {street} ({scope}, {change}): it would cost {cost}. Nothing was changed."
    if answer["upgraded"]:
        return f"Upgraded {street} ({scope}, {change}) for {cost}."
    return f"Did not upgrade {street} ({scope}, {change})."


def reverse_road(arguments: argparse.Namespace) -> str:
    if arguments.at:
        layer = arguments.layer or "surface"
        answer = send("reverse_road_at", *arguments.at, layer)
    elif arguments.line is not None:
        answer = send("reverse_road_id", arguments.line, "line")
    else:
        answer = send("reverse_road_id", arguments.segment, "segment")

    if not answer["found"]:
        if arguments.at:
            layer = arguments.layer or "surface"
            where = format_point(*arguments.at)
            msg = f"No network segment found at {where}." if layer == "surface" else f"No network segment found at {where} on the {layer} layer."
        else:
            seg_id = arguments.line if arguments.line is not None else arguments.segment
            msg = f"There is no network segment {seg_id}."
        raise GameError(msg)

    old_ids = answer["old_segments"]
    new_ids = answer["new_segments"]
    street = answer["street"]
    road_type = answer["road_type"]
    if len(old_ids) == 1:
        scope = f"segment {old_ids[0]} → {new_ids[0]}" if answer["reversed"] and len(new_ids) == 1 else f"segment {old_ids[0]}"
    else:
        scope = (
            f"{len(old_ids)} segments: {', '.join(map(str, old_ids))} → {', '.join(map(str, new_ids))}"
            if answer["reversed"] and new_ids
            else f"line of {len(old_ids)} segments ({', '.join(map(str, old_ids))})"
        )

    if not answer["reversed"]:
        lines = [
            f"Did not reverse {street} ({scope}, {road_type}).",
            f"The game refused it: {'; '.join(answer['errors'])}",
        ]
        raise GameError("\n".join(lines))

    return (
        f"Reversed {street} ({scope}, {road_type}): "
        f"traffic now flows junction {answer['new_flow_start']} → junction {answer['new_flow_end']} "
        f"(was {answer['old_flow_start']} → {answer['old_flow_end']})."
    )


def network_headline(answer: dict, preview: bool) -> str:
    cost = format_money(answer["cost_cents"])
    kind = f"curved {answer['type']}" if answer.get("curved") else answer["type"]
    levels = answer.get("levels") or []
    if levels and levels != ["ground"]:
        kind += f" ({' → '.join(levels)})"
    if preview:
        return f"Preview of {kind}: it would cost {cost}. Nothing was built."
    if answer["built"]:
        return f"Built {kind} for {cost}."
    return f"Did not build {kind}."


def network_end(
    label: str,
    x: float,
    z: float,
    elevation: float,
    description: str,
    requested: list[float],
    requested_elevation: float,
    show_elevation: bool,
    junction: int | None,
) -> str:
    height = f" at {format_elevation(elevation)}" if show_elevation else ""
    line = f"{label} {format_point(x, z)}{height} {description}"
    snaps = []
    if abs(x - requested[0]) > SNAP_NOTICE_DISTANCE or abs(z - requested[1]) > SNAP_NOTICE_DISTANCE:
        snaps.append(f"from {format_point(*requested)}")
    if abs(elevation - requested_elevation) > SNAP_NOTICE_DISTANCE:
        snaps.append(f"elevation from {format_elevation(requested_elevation)}")
    if snaps:
        line += f" (snapped {', '.join(snaps)})"
    if junction and f"junction {junction}" not in description:
        line += f"; it is now junction {junction}"
    return line + "."


def capture(
    image: Path,
    area: GroundArea,
    rotation: float,
    tilt: float,
    pixels: int,
    overlay: str = PLAIN,
    tab: str = "",
    target: tuple[str, str, str] = ("", "", ""),
) -> dict:
    return send("look", area.centre_x, area.centre_z, area.width, rotation, tilt, pixels, image, overlay, tab, *target,
                reply_timeout=SCREENSHOT_REPLY_TIMEOUT_SECONDS)


def route_target_of(arguments: argparse.Namespace) -> tuple[str, str, str]:
    if arguments.target_segment is not None:
        return ("segment", str(arguments.target_segment), "")
    if arguments.target_building is not None:
        return ("building", str(arguments.target_building), "")
    if arguments.target_at is not None:
        return ("at", str(arguments.target_at[0]), str(arguments.target_at[1]))
    return ("", "", "")


def format_route_trace(answer: dict) -> str:
    kind = answer["target_kind"]
    target_id = answer["target_id"]
    name = answer["target_name"]
    street = answer.get("target_street") or ""
    where = format_point(answer["target_x"], answer["target_z"])
    if kind == "segment":
        detail = f"segment {target_id}, {street}" if street else f"segment {target_id}"
        target_label = f"{name} ({detail}) at {where}"
    else:
        target_label = f"{name} (building {target_id}) at {where}"

    total = answer["route_total"]
    if total == 0:
        return f"Tracing traffic routes through {target_label}: 0 active routes right now."

    categories = [
        ("private vehicle", "private vehicles", answer["route_private"]),
        ("truck", "trucks", answer["route_trucks"]),
        ("city service vehicle", "city service vehicles", answer["route_services"]),
        ("public transport", "public transport", answer["route_transit"]),
        ("pedestrian", "pedestrians", answer["route_pedestrians"]),
    ]
    parts = [f"{count} {singular if count == 1 else plural}" for singular, plural, count in categories if count > 0]
    breakdown = f" ({', '.join(parts)})" if parts else ""
    if answer.get("route_capped"):
        return f"Tracing traffic routes through {target_label}: {total}+ active routes (game cap {total} shown{breakdown})."
    noun = "route" if total == 1 else "routes"
    return f"Tracing traffic routes through {target_label}: {total} active {noun}{breakdown}."


def look(arguments: argparse.Namespace) -> str:
    image = arguments.out.resolve()
    area = GroundArea(*arguments.centre, arguments.width)
    overlay = overlay_of(arguments)
    target = route_target_of(arguments)
    tab = arguments.tab or ("routes" if target[0] else "")
    answer = capture(image, area, rotation=arguments.rotation, tilt=arguments.tilt, pixels=arguments.pixels, overlay=overlay, tab=tab, target=target)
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
        width, height = append_legend(image, zone_colours(), title="Zones")
        lines[0] = f"Saved {image} ({width} × {height} pixels)."
        lines.append(f"It shows the zone grid the way the game draws it while the zoning tool is open. "
                     f"A strip below the map, {height - arguments.pixels} pixels high, shows the colour of each unlocked zone type; unzoned cells have grid lines only.")
    elif arguments.view:
        legend = info_view_legend(arguments.view, tab)
        label = answer["view_title"] + (f" - {answer['tab_title']}" if answer.get("tab_title") else "")
        width, height = append_legend(image, legend, title=label)
        lines[0] = f"Saved {image} ({width} × {height} pixels)."
        if legend:
            lines.append(f"It shows the game's {label} info view. "
                         f"A strip below the map, {height - arguments.pixels} pixels high, shows the view's legend.")
        else:
            lines.append(f"It shows the game's {label} info view.")
        if target[0]:
            lines.append(format_route_trace(answer))
        elif answer.get("view_title") == "Traffic Routes" and answer.get("tab_title") == "Routes":
            lines.append("No target selected. Pass --target-segment ID, --target-building ID, or --target-at X Z to trace traffic routes through a road or building.")
    return "\n".join(lines)


def overlay_of(arguments: argparse.Namespace) -> str:
    if arguments.zones:
        return ZONES
    return arguments.view or PLAIN


def info_view_legend(view: str, tab: str = "") -> list[LegendEntry]:
    entries: list[LegendEntry] = []
    for row in send("info_view_legend", view, tab)["legend"]:
        parts = row.split(FIELD_SEPARATOR)
        if parts[0] == "swatch":
            _, group, label, colour = parts
            text = f"{group}: {label}" if group else label
            entries.append(LegendSwatch(text, rgb(colour)))
        elif parts[0] == "gradient":
            _, group, low, high, hexes, steps = parts
            colours = tuple(rgb(hex_colour) for hex_colour in hexes.split(","))
            entries.append(LegendGradient(group, low, high, colours, int(steps)))
    return entries


def rgb(colour: str) -> tuple[int, int, int]:
    return tuple(int(colour[i:i + 2], 16) for i in (0, 2, 4))


def zone_colours() -> list[LegendEntry]:
    rows = [row.split(FIELD_SEPARATOR) for row in send("zone_types")["types"]]
    return [LegendSwatch(title, rgb(colour))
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


def buy_tile(arguments: argparse.Namespace) -> str:
    mode = "preview" if arguments.preview else "buy"
    answer = send("buy_tile", *arguments.at, mode)
    bounds = f"x {answer['min_x']:.0f} to {answer['max_x']:.0f}, z {answer['min_z']:.0f} to {answer['max_z']:.0f}"
    price = format_money(answer["price_cents"])

    if arguments.preview:
        lines = [f"Preview of tile {bounds}: it would cost {price}. Nothing was bought."]
    elif answer["bought"]:
        lines = [f"Bought tile {bounds} for {price}. You now own {answer['owned_count']} of at most {answer['most_you_can_own']} tiles."]
    else:
        lines = [f"Did not buy tile {bounds}."]

    lines += tile_details(answer)
    if answer["errors"]:
        refusal = "The game would refuse it" if arguments.preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(answer['errors'])}")
    if not arguments.preview and not answer["bought"]:
        raise GameError("\n".join(lines))
    return "\n".join(lines)


def tile_details(answer: dict) -> list[str]:
    water = "yes" if answer["has_water"] else "no"
    connections = ", ".join(answer["connections"]) or "none"
    return [
        f"Buildable land: {answer['buildable_percent']}%. Water: {water}.",
        f"Connections: {connections}.",
        f"Resources: fertile land {answer['fertile_percent']}%, forestry {answer['forestry_percent']}%, "
        f"oil {answer['oil_percent']}%, ore {answer['ore_percent']}%.",
    ]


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
        lines += ["", kind, *table(["id", "type", "level", "direction", "lanes", "ends", "length"], [network_row(item, graph.junctions) for item in shown])]
        lines += ["", "junctions", *table(["id", "position", "elevation", "roads"],
                                         [[str(j.id), f"({j.x:.1f}, {j.z:.1f})", format_elevation(j.elevation), str(j.roads)] for j in junctions])]
    if len(found) > len(shown):
        lines += ["", f"Showing the {len(shown)} {kind} nearest the centre; {len(found) - len(shown)} more. Use a smaller --width to see the rest."]
    return "\n".join(lines)


def network_row(item: Line, junctions: dict) -> list[str]:
    sample = item.sample
    end_names = [CONTINUES_LABEL if end is CONTINUES_OUTSIDE else str(end) for end in (item.first, item.last)]
    has_lanes = sample.lanes > 0
    direction = ("one-way" if sample.one_way else "two-way") if has_lanes else "-"
    joint = " → " if sample.one_way else " — "
    level = format_line_level(item, junctions)
    return [str(item.id), sample.type, level, direction, str(sample.lanes) if has_lanes else "-",
            joint.join(end_names), f"{item.length:.0f} m"]


def format_line_level(item: Line, junctions: dict) -> str:
    level = item.sample.level
    node_ids = {node for segment in item.segments for node in (segment.start, segment.end)}
    elevations = [junctions[node].elevation for node in node_ids if node in junctions]
    if not elevations:
        return level
    low, high = min(elevations), max(elevations)
    if low == 0 and high == 0:
        return level
    if low == high:
        return f"{level} ({format_elevation(low)})"
    start_elev = junctions[item.first_node].elevation if item.first_node in junctions else low
    end_elev = junctions[item.last_node].elevation if item.last_node in junctions else high
    if start_elev != end_elev and min(start_elev, end_elev) == low and max(start_elev, end_elev) == high:
        return f"{level} ({format_elevation(start_elev)} to {format_elevation(end_elev)})"
    return f"{level} ({format_elevation(low)} to {format_elevation(high)})"


def buildings(arguments: argparse.Namespace) -> str:
    if arguments.offset < 0:
        raise GameError("offset must be 0 or greater")
    mode = "zoned" if arguments.zoned else "service"
    if arguments.centre:
        area = GroundArea(*arguments.centre, arguments.width)
        area_fields = ["area", area.centre_x, area.centre_z, area.width]
        scope = f"in x {area.min_x:.0f} to {area.max_x:.0f} and z {area.min_z:.0f} to {area.max_z:.0f}"
    else:
        area_fields = ["all", "", "", ""]
        scope = "in the city"
    answer = send(
        "list_buildings",
        mode,
        *area_fields,
        arguments.service or "",
        arguments.building_type or "",
    )
    rows = [row.split(FIELD_SEPARATOR) for row in answer["rows"]]
    total = answer["total"]
    start = arguments.offset
    shown = rows[start:start + MOST_ITEMS_LISTED]
    noun = "zoned building" if arguments.zoned else "service building"
    plural = noun if total == 1 else f"{noun}s"
    header = f"Found {total} {plural} {scope}."
    if total > MOST_ITEMS_LISTED:
        counts: dict[str, int] = {}
        for row in rows:
            category = row[3] or "Other"
            counts[category] = counts.get(category, 0) + 1
        summary = ", ".join(f"{name}: {count}" for name, count in sorted(counts.items()))
        header = f"Found {total} {plural} {scope} ({summary})."
    lines = [header]
    if shown:
        if arguments.zoned:
            table_rows = [
                [bid, name, category, extra, f"({x}, {z})", street or "-", state]
                for bid, name, _, category, x, z, street, state, extra in shown
            ]
            lines += ["", *table(["id", "name", "zone", "level", "position", "street", "state"], table_rows)]
        else:
            table_rows = [
                [bid, kind_name if name == kind_name else f"{name} ({kind_name})", category or "-", f"({x}, {z})", street or "-", state, extra or "-"]
                for bid, name, kind_name, category, x, z, street, state, extra in shown
            ]
            lines += ["", *table(["id", "building", "service", "position", "street", "state", "status"], table_rows)]
    if total > MOST_ITEMS_LISTED or start > 0:
        if shown:
            end = start + len(shown)
            next_hint = f", or continue with --offset {end}" if end < total else ""
            lines += ["", f"Showing {start + 1}–{end} of {total}. Narrow with --service, --type or --centre/--width{next_hint}."]
        elif total > 0:
            lines += ["", f"Offset {start} is past the {total} matching {plural}."]
    return "\n".join(lines)


def problems(arguments: argparse.Namespace) -> str:
    found = parse_problems(send("problems")["problems"])
    remember(found)
    if arguments.centre:
        area = GroundArea(*arguments.centre, arguments.width)
        found = [problem for problem in found if area.contains((problem.x, problem.z))]
    return "\n".join(full_list(found))


def info(arguments: argparse.Namespace) -> str:
    if not arguments.view:
        rows = [row.split(FIELD_SEPARATOR) for row in send("info_views")["views"]]
        unlocked = [[slug, title, "stats + overlay" if has_stats == "1" else "overlay only", tabs or "-"]
                    for slug, title, is_unlocked, has_stats, tabs, _ in rows if is_unlocked == "1"]
        locked = [[slug, title, unlock_text]
                  for slug, title, is_unlocked, _, _, unlock_text in rows if is_unlocked == "0"]
        lines = []
        if unlocked:
            lines += ["unlocked", *table(["view", "title", "mode", "tabs"], unlocked)]
        if locked:
            if lines:
                lines.append("")
            lines += ["locked", *table(["view", "title", "unlocks when"], locked)]
        lines += ["", "Use csai info VIEW [--guide] for panel stats (and the game's advisor note), or csai look --view VIEW [--tab TAB] for the map overlay."]
        return "\n".join(lines)

    answer = send("info_view", arguments.view, "guide" if arguments.guide else "")
    if answer["has_stats"]:
        lines = list(answer["lines"])
    else:
        lines = [
            answer["title"],
            f"This info view has no summary numbers on its panel. Use csai look --view {answer['slug']} to inspect it visually.",
        ]
    if arguments.guide:
        guide = answer.get("guide", "")
        lines += ["", "Guide:", guide] if guide else ["", "No in-game guide text is available for this view."]
    return "\n".join(lines)


def demand(arguments: argparse.Namespace) -> str:
    bars = [row.split(FIELD_SEPARATOR) for row in send("demand")["bars"]]
    return "\n".join(f"{tooltip} (bar {fill} of 100)" for tooltip, fill in bars)


def economy(arguments: argparse.Namespace) -> str:
    mode = "details" if arguments.details else "overview"
    return format_economy(send("economy", mode), details=arguments.details)


def set_tax(arguments: argparse.Namespace) -> str:
    answer = send("set_tax", arguments.zone, arguments.rate)
    return f"Set {answer['zone']} tax rate from {answer['previous_rate']}% to {answer['rate']}%."


def set_budget(arguments: argparse.Namespace) -> str:
    answer = send("set_budget", arguments.service, arguments.percent)
    return f"Set {answer['service']} budget from {answer['previous_percent']}% to {answer['percent']}%."


def loan(arguments: argparse.Namespace) -> str:
    answer = send("loan", arguments.action, arguments.bank)
    money = format_money(answer["money_cents"])
    if answer["action"] == "take":
        return (f"Took {answer['bank']} loan (slot {answer['slot']}): "
                f"+{format_cents(answer['amount_cents'])} at {answer['interest_pct']}% for {answer['length_weeks']} weeks "
                f"({format_cents(answer['weekly_cents'])}/week, total {format_cents(answer['total_cents'])}). "
                f"Money is now {money}.")
    return f"Repaid {answer['bank']} loan (slot {answer['slot']}) for {format_cents(answer['paid_cents'])}. Money is now {money}."


def problem_changes() -> list[str]:
    now = parse_problems(send("problems")["problems"])
    lines = changes(last_reported(), now)
    remember(now)
    return lines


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


def building_types(arguments: argparse.Namespace) -> str:
    answer = send("building_types")
    types = parse_building_types(answer["types"], answer["tooltips"])
    if arguments.name:
        matches = [building for building in types if building.name.lower() == arguments.name.lower()]
        if not matches:
            raise GameError(f"no building called '{arguments.name}'")
        return "\n".join(details(matches[0]))
    unlocked = [building for building in types if building.unlocked]
    locked = [building for building in types if not building.unlocked]
    lines = ["unlocked", *table(["name", "menu", "cost", "upkeep", "size", "placed"], [
        [b.name, b.service, b.value("cost"), b.value("upkeep"), b.size, b.placed] for b in by_menu(unlocked)])]
    if locked:
        lines += ["", "locked", *table(["name", "menu", "unlocks when", "progress"], [
            [b.name, b.service, b.requirement, f"{b.current} / {b.target}"] for b in by_menu(locked)])]
    lines += ["", "csai building_types NAME shows one building's full description, as its tooltip in the build menu does."]
    return "\n".join(lines)


def by_menu(types: list[BuildingType]) -> list[BuildingType]:
    menus = list(dict.fromkeys(building.service for building in types))
    return sorted(types, key=lambda building: menus.index(building.service))


def place_building(arguments: argparse.Namespace) -> str:
    rotation = "auto" if arguments.rotation is None else game_rotation(arguments.rotation)
    mode = "preview" if arguments.preview else "build"
    answer = send("place_building", arguments.type, *arguments.at, rotation, mode)
    position = (answer["x"], answer["z"])
    where = f"at {format_point(*position)}, front facing {front_heading(answer['angle']):.0f}°"
    if distance_to(arguments.at, position) > SNAP_NOTICE_DISTANCE:
        where += f" (moved from {format_point(*arguments.at)})"
    cost = format_money(answer["cost_cents"])
    if arguments.preview:
        lines = [f"Preview of {answer['type']} {where}: it would cost {cost}. Nothing was built."]
    elif answer["built"]:
        lines = [f"Built {answer['type']} as building {answer['building']} {where}, for {cost}."]
    else:
        lines = [f"Did not build {answer['type']}."]
    if answer.get("estimate"):
        lines.append(answer["estimate"])
    if answer["errors"]:
        refusal = "The game would refuse it" if arguments.preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(answer['errors'])}")
    lines += collision_lines(answer["collisions"], arguments.preview, refused=bool(answer["errors"]))
    if not arguments.preview and not answer["built"]:
        raise GameError("\n".join(lines))
    return "\n".join(lines)


def bulldoze(arguments: argparse.Namespace) -> str:
    answer = send_bulldoze(arguments)
    if not answer["found"]:
        message = nothing_to_bulldoze(arguments)
        if arguments.preview and arguments.at:
            return message
        raise GameError(message)

    target = bulldoze_target(answer)
    if answer["errors"]:
        return bulldoze_refusal(target, answer["errors"], arguments.preview)

    refund = format_money(answer["refund_cents"])
    if arguments.preview:
        return f"Preview: would bulldoze {target}. Refund: {refund}. Nothing was bulldozed."
    return f"Bulldozed {target}. Refund: {refund}."


def send_bulldoze(arguments: argparse.Namespace) -> dict:
    mode = "preview" if arguments.preview else "bulldoze"
    if arguments.at:
        return send("bulldoze_at", *arguments.at, arguments.layer or "surface", mode)
    if arguments.segment is not None:
        return send("bulldoze_segment", arguments.segment, mode)
    return send("bulldoze_building", arguments.building, mode)


def nothing_to_bulldoze(arguments: argparse.Namespace) -> str:
    if arguments.segment is not None:
        return f"There is no network segment {arguments.segment}."
    if arguments.building is not None:
        return f"There is no building {arguments.building}."
    layer = arguments.layer or "surface"
    where = format_point(*arguments.at)
    if layer == "surface":
        return f"Nothing to bulldoze at {where}."
    return f"Nothing to bulldoze at {where} on the {layer} layer."


def bulldoze_target(answer: dict) -> str:
    where = format_point(answer["x"], answer["z"])
    if answer["secondary_id"]:
        label = f"segments {answer['id']} and {answer['secondary_id']}"
    else:
        label = f"{answer['kind']} {answer['id']}"
    return f"{answer['name']} ({label}) at {where}"


def bulldoze_refusal(target: str, errors: list[str], preview: bool) -> str:
    reasons = "; ".join(errors)
    if preview:
        return f"Preview: {target}.\nThe game would refuse it: {reasons}"
    raise GameError(f"Did not bulldoze {target}.\nThe game refused it: {reasons}")


def inspect_object(arguments: argparse.Namespace) -> str:
    if arguments.at:
        answer = send("inspect_at", *arguments.at, arguments.layer or "surface")
    elif arguments.segment is not None:
        answer = send("inspect_segment", arguments.segment)
    elif arguments.junction is not None:
        answer = send("inspect_junction", arguments.junction)
    elif arguments.line is not None:
        answer = send("inspect_line", arguments.line)
    elif arguments.district is not None:
        answer = send("inspect_district", arguments.district)
    else:
        answer = send("inspect_building", arguments.building)
    if not answer["found"]:
        raise GameError(answer.get("reason") or nothing_to_inspect(arguments))
    return format_inspect(answer)


def nothing_to_inspect(arguments: argparse.Namespace) -> str:
    if arguments.segment is not None:
        return f"There is no network segment {arguments.segment}."
    if arguments.junction is not None:
        return f"There is no junction {arguments.junction}."
    if arguments.line is not None:
        return f"There is no transit line {arguments.line}."
    if arguments.district is not None:
        return f"There is no district '{arguments.district}'."
    if arguments.building is not None:
        return f"There is no building {arguments.building}."
    layer = arguments.layer or "surface"
    where = format_point(*arguments.at)
    if layer == "surface":
        return f"Nothing to inspect at {where}."
    return f"Nothing to inspect at {where} on the {layer} layer."


def transit_lines(arguments: argparse.Namespace) -> str:
    mode_filter = arguments.mode or ""
    answer = send("transit_lines", mode_filter)
    rows = [row.split(FIELD_SEPARATOR) for row in answer["lines"]]
    scope = f"{mode_filter} " if mode_filter else ""
    if not rows:
        lines = [f"No {scope}transit lines in the city."]
    else:
        noun = "line" if len(rows) == 1 else "lines"
        lines = [f"Found {len(rows)} {scope}transit {noun}."]
        table_rows = []
        for (
            line_id, name, mode, status, schedule, stops, length_m,
            active_veh, target_veh, budget_pct, residents, tourists, trips_saved, color,
        ) in rows:
            total_pax = int(residents) + int(tourists)
            length_i = int(length_m)
            length_str = f"{length_i / 1000:.1f} km" if length_i >= 1000 else f"{length_i} m"
            table_rows.append([
                line_id,
                name,
                mode,
                status,
                schedule,
                stops,
                length_str,
                f"{active_veh}/{target_veh}",
                f"{budget_pct}%",
                f"{total_pax:,}",
                f"{trips_saved}%",
                color,
            ])
        lines += ["", *table(
            ["id", "name", "mode", "status", "schedule", "stops", "length", "vehicles", "budget", "pax/wk", "saved", "color"],
            table_rows,
        )]
    if answer.get("has_bus_lines") and (not mode_filter or mode_filter == "bus"):
        if answer["bus_depot_count"] == 0:
            lines += ["", "Warning: no Bus Depot is built — bus lines will stay at 0 vehicles until you place and power a Bus Depot."]
        elif answer["active_bus_depot_count"] == 0:
            lines += ["", "Warning: all Bus Depots are currently turned off — bus lines cannot spawn vehicles."]
    return "\n".join(lines)


def create_transit_line(arguments: argparse.Namespace) -> str:
    if len(arguments.stops) < 2:
        raise GameError("a transit line needs at least 2 stops")
    stops_encoded = ";".join(f"{x},{z}" for x, z in arguments.stops)
    mode = "preview" if arguments.preview else "create"
    budget = "" if arguments.budget is None else str(arguments.budget)
    answer = send(
        "create_transit_line",
        arguments.mode,
        stops_encoded,
        arguments.name or "",
        arguments.color or "",
        budget,
        arguments.schedule or "24h",
        mode,
        reply_timeout=SCREENSHOT_REPLY_TIMEOUT_SECONDS,
    )

    length_m = answer["length_m"]
    length_str = f"{length_m / 1000:.2f} km ({length_m:.0f} m)" if length_m >= 1000 else f"{length_m:.0f} m"
    stops = answer["stops"]
    stop_count = len(stops)
    valid = answer["valid"]

    target_veh = answer["target_vehicles"]
    veh_noun = "vehicle" if target_veh == 1 else "vehicles"
    if arguments.preview:
        if valid:
            lines = [
                f"Preview of {answer['mode']} line '{answer['name']}' ({stop_count} stops, {length_str}, "
                f"target {target_veh} {veh_noun} at {answer['budget_pct']}% budget, schedule {answer['schedule']}, color {answer['color']}). Nothing was created."
            ]
        else:
            lines = [f"Preview of {answer['mode']} line ({stop_count} stops): route is incomplete or disconnected. Nothing was created."]
    elif answer["created"]:
        lines = [
            f"Created {answer['mode']} line '{answer['name']}' as line {answer['line_id']} "
            f"({stop_count} stops, {length_str}, target {target_veh} {veh_noun} at {answer['budget_pct']}% budget, schedule {answer['schedule']}, color {answer['color']})."
        ]
    else:
        lines = [f"Did not create {answer['mode']} line."]

    if stops:
        lines.append("Stops:")
        for row in stops:
            idx, node_id, x, z, elev, req_x, req_z, location, hop_m, hop_status = row.split(FIELD_SEPARATOR)
            next_idx = (int(idx) + 1) % stop_count
            elev_i = int(elev)
            height = f", {format_elevation(elev_i)}" if elev_i != 0 else ""
            loc = f" {location}" if location else ""
            snapped = ""
            if distance_to([float(req_x), float(req_z)], (float(x), float(z))) > SNAP_NOTICE_DISTANCE:
                snapped = f" (snapped from ({req_x}, {req_z}))"
            hop = f"→ {hop_m} m to stop {next_idx}" if hop_status == "ok" else f"→ NO PATH to stop {next_idx}"
            lines.append(f"  {idx}: ({x}, {z}){height}{loc}{snapped} {hop}")

    if answer.get("bus_depot_warning"):
        lines.append(f"Warning: {answer['bus_depot_warning']}")

    if answer["errors"]:
        refusal = "The game would refuse it" if arguments.preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(answer['errors'])}")

    if not arguments.preview and not answer["created"]:
        raise GameError("\n".join(lines))
    return "\n".join(lines)


def set_transit_line(arguments: argparse.Namespace) -> str:
    stop_action = ""
    stop_index = ""
    stop_x = ""
    stop_z = ""
    if arguments.add_stop is not None:
        stop_action = "add"
        stop_index = "" if arguments.at_index is None else str(arguments.at_index)
        stop_x, stop_z = str(arguments.add_stop[0]), str(arguments.add_stop[1])
    elif arguments.move_stop is not None:
        stop_action = "move"
        stop_index = str(int(arguments.move_stop[0]))
        stop_x, stop_z = str(float(arguments.move_stop[1])), str(float(arguments.move_stop[2]))
    elif arguments.remove_stop is not None:
        stop_action = "remove"
        stop_index = str(arguments.remove_stop)

    budget = "" if arguments.budget is None else str(arguments.budget)
    answer = send(
        "set_transit_line",
        arguments.line_id,
        arguments.name or "",
        arguments.color or "",
        budget,
        arguments.schedule or "",
        stop_action,
        stop_index,
        stop_x,
        stop_z,
        reply_timeout=SCREENSHOT_REPLY_TIMEOUT_SECONDS,
    )
    if not answer["found"]:
        raise GameError(f"There is no transit line {arguments.line_id}.")

    changes = "; ".join(answer["changes"])
    length_m = answer["length_m"]
    length_str = f"{length_m / 1000:.2f} km ({length_m:.0f} m)" if length_m >= 1000 else f"{length_m:.0f} m"
    lines = [
        f"Updated {answer['mode']} line '{answer['name']}' (line {answer['line_id']}): {changes}.",
        f"Now {answer['stop_count']} stops, {length_str}, vehicles {answer['active_vehicles']}/{answer['target_vehicles']} "
        f"(budget {answer['budget_pct']}%, schedule {answer['schedule']}, color {answer['color']}).",
    ]
    stops = answer.get("stops") or []
    if stops:
        lines.append("Stops:")
        for row in stops:
            idx, x, z, elev, location, hop_m = row.split(FIELD_SEPARATOR)
            next_idx = (int(idx) + 1) % len(stops)
            elev_i = int(elev)
            height = f", {format_elevation(elev_i)}" if elev_i != 0 else ""
            loc = f" {location}" if location else ""
            lines.append(f"  {idx}: ({x}, {z}){height}{loc} → {hop_m} m to stop {next_idx}")
    return "\n".join(lines)


def delete_transit_line(arguments: argparse.Namespace) -> str:
    answer = send("delete_transit_line", arguments.line_id)
    if not answer["found"]:
        raise GameError(f"There is no transit line {arguments.line_id}.")
    s_noun = "stop" if answer["stops"] == 1 else "stops"
    v_noun = "vehicle" if answer["vehicles"] == 1 else "vehicles"
    return (
        f"Deleted {answer['mode']} line '{answer['name']}' (line {answer['line_id']}; "
        f"removed {answer['stops']} {s_noun} and released {answer['vehicles']} {v_noun})."
    )


def set_junction(arguments: argparse.Namespace) -> str:
    if arguments.lights is not None:
        answer = send("set_junction_lights", arguments.junction_id, arguments.lights)
        if not answer["found"]:
            raise GameError(f"There is no junction {arguments.junction_id}.")
        where = format_point(answer["x"], answer["z"])
        state = "on" if answer["is_on"] else "off"
        if answer["was_on"] == answer["is_on"]:
            lines = [f"Junction {answer['junction_id']} at {where} already has traffic lights {state}."]
        else:
            lines = [f"Turned traffic lights {state} at junction {answer['junction_id']} at {where}."]
        stop_count = answer["stop_sign_count"]
        if stop_count > 0:
            noun = "leg" if stop_count == 1 else "legs"
            if answer["is_on"]:
                lines.append(f"Note: {stop_count} incoming {noun} have stop signs that will be ignored while traffic lights are on.")
            else:
                lines.append(f"Note: {stop_count} incoming {noun} have stop signs that are now active.")
        return "\n".join(lines)

    answer = send("set_junction_stop_sign", arguments.junction_id, arguments.segment, arguments.stop_sign)
    if not answer["found"]:
        if answer.get("missing") == "segment":
            raise GameError(f"There is no network segment {arguments.segment}.")
        raise GameError(f"There is no junction {arguments.junction_id}.")
    where = format_point(answer["x"], answer["z"])
    leg = f"segment {answer['segment_id']} ({answer['street']})"
    if answer["was_on"] == answer["is_on"]:
        state = "already has a stop sign" if answer["is_on"] else "already has no stop sign"
        return f"At junction {answer['junction_id']} {where}, {leg} {state}."
    verb = "Placed stop sign on" if answer["is_on"] else "Removed stop sign from"
    return f"{verb} {leg} entering junction {answer['junction_id']} at {where}."


def priority_road(arguments: argparse.Namespace) -> str:
    if arguments.at:
        layer = arguments.layer or "surface"
        answer = send("priority_road_at", *arguments.at, layer, arguments.state)
    else:
        answer = send("priority_road_id", arguments.segment, arguments.state)
    if not answer["found"]:
        if arguments.at:
            layer = arguments.layer or "surface"
            where = format_point(*arguments.at)
            msg = f"No road segment found at {where}." if layer == "surface" else f"No road segment found at {where} on the {layer} layer."
        else:
            msg = f"There is no network segment {arguments.segment}."
        raise GameError(msg)

    street = answer["street"]
    changed = answer["side_legs_changed"]
    junctions = answer["junction_count"]
    junction_ids = answer.get("junctions") or []
    j_noun = "junction" if junctions == 1 else "junctions"
    j_list = f": {', '.join(str(j) for j in junction_ids)}" if junction_ids else ""
    l_noun = "side-road leg" if changed == 1 else "side-road legs"
    if answer["was_priority"] == answer["is_priority"] and changed == 0:
        state = "already a priority road" if answer["is_priority"] else "not a priority road"
        lines = [f"{street} is {state}."]
    elif answer["is_priority"]:
        lines = [f"Enabled priority road on {street} (placed stop signs on {changed} {l_noun} across {junctions} {j_noun}{j_list})."]
    else:
        lines = [f"Disabled priority road on {street} (cleared stop signs on {changed} {l_noun} across {junctions} {j_noun}{j_list})."]

    signalized = answer.get("signalized_junctions") or []
    if answer["is_priority"] and signalized:
        ids = ", ".join(str(j) for j in signalized)
        j_word = "junction" if len(signalized) == 1 else "junctions"
        lines.append(
            f"Warning: traffic lights are still on at {j_word} {ids}. "
            "Cars ignore stop signs wherever traffic lights are on — turn them off with csai set_junction <ID> --lights off if you want priority stop signs to take effect there."
        )
    return "\n".join(lines)


def switch_building(arguments: argparse.Namespace) -> str:
    if arguments.at:
        answer = send("switch_building_at", *arguments.at, arguments.state)
    else:
        answer = send("switch_building_id", arguments.building, arguments.state)
    if not answer["found"]:
        if arguments.building is not None:
            raise GameError(f"There is no building {arguments.building}.")
        raise GameError(f"No building found at {format_point(*arguments.at)}.")
    target = f"{answer['name']} (building {answer['id']}) at {format_point(answer['x'], answer['z'])}"
    state_word = "on" if answer["enabled"] else "off"
    if answer["was_enabled"] == answer["enabled"]:
        lines = [f"{target} is already turned {state_word}."]
    else:
        lines = [f"Turned {target} {state_word}."]
    if answer["status"]:
        lines.append(f"Status: {answer['status']}")
    if answer["upkeep"]:
        upkeep = answer["upkeep"]
        lines.append(upkeep if upkeep.lower().startswith("upkeep:") else f"Upkeep: {upkeep}")
    if not answer["enabled"] and answer["emptying"]:
        lines.append("Note: this facility is set to empty, so emptying trucks will pause while it is turned off.")
    return "\n".join(lines)


def empty_building(arguments: argparse.Namespace) -> str:
    if arguments.at:
        answer = send("empty_building_at", *arguments.at, arguments.action)
    else:
        answer = send("empty_building_id", arguments.building, arguments.action)
    if not answer["found"]:
        if arguments.building is not None:
            raise GameError(f"There is no building {arguments.building}.")
        raise GameError(f"No building found at {format_point(*arguments.at)}.")
    target = f"{answer['name']} (building {answer['id']}) at {format_point(answer['x'], answer['z'])}"
    if answer["was_emptying"] == answer["emptying"]:
        state = "already emptying" if answer["emptying"] else "not currently emptying"
        lines = [f"{target} is {state}."]
    elif answer["emptying"]:
        lines = [f"Started emptying {target}."]
    else:
        lines = [f"Stopped emptying {target}."]
    if answer["status"]:
        lines.append(f"Status: {answer['status']}")
    if answer["emptying"] and not answer["enabled"]:
        lines.append("Note: this building is currently turned off, so emptying trucks will not run until you turn it back on.")
    return "\n".join(lines)


def allow_intercity_trains(arguments: argparse.Namespace) -> str:
    if arguments.at:
        answer = send("allow_intercity_trains_at", *arguments.at, arguments.state)
    else:
        answer = send("allow_intercity_trains_id", arguments.building, arguments.state)
    if not answer["found"]:
        if arguments.building is not None:
            raise GameError(f"There is no building {arguments.building}.")
        raise GameError(f"No building found at {format_point(*arguments.at)}.")
    target = f"{answer['name']} (building {answer['id']}) at {format_point(answer['x'], answer['z'])}"
    if answer["was_allowed"] == answer["allowed"]:
        state = "already allows intercity trains" if answer["allowed"] else "already blocks intercity trains"
        lines = [f"{target} {state}."]
    elif answer["allowed"]:
        lines = [f"Enabled intercity trains at {target}."]
    else:
        lines = [f"Disabled intercity trains at {target}."]
    if answer["status"]:
        lines.append(f"Status: {answer['status']}")
    if not answer["enabled"]:
        lines.append("Note: this station is currently turned off.")
    return "\n".join(lines)


def relocate_building(arguments: argparse.Namespace) -> str:
    rotation = "auto" if arguments.rotation is None else game_rotation(arguments.rotation)
    mode = "preview" if arguments.preview else "relocate"
    if arguments.origin:
        answer = send("relocate_building_from", *arguments.origin, *arguments.destination, rotation, mode)
    else:
        answer = send("relocate_building_id", arguments.building, *arguments.destination, rotation, mode)
    if not answer["found"]:
        if arguments.building is not None:
            raise GameError(f"There is no building {arguments.building}.")
        raise GameError(f"No building found at {format_point(*arguments.origin)}.")

    position = (answer["x"], answer["z"])
    where = f"to {format_point(*position)}, front facing {front_heading(answer['angle']):.0f}°"
    if distance_to(arguments.destination, position) > SNAP_NOTICE_DISTANCE:
        where += f" (snapped from {format_point(*arguments.destination)})"
    cost = format_money(answer["cost_cents"])
    target = f"{answer['name']} (building {answer['building']})"
    if arguments.preview:
        lines = [f"Preview of relocating {target} {where}: it would cost {cost}. Nothing was moved."]
    elif answer["relocated"]:
        old = format_point(answer["old_x"], answer["old_z"])
        lines = [f"Relocated {target} from {old} {where}, for {cost}."]
    else:
        lines = [f"Did not relocate {target}."]
    if answer.get("estimate"):
        lines.append(answer["estimate"])
    if answer["errors"]:
        refusal = "The game would refuse it" if arguments.preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(answer['errors'])}")
    lines += collision_lines(answer["collisions"], arguments.preview, refused=bool(answer["errors"]))
    if not arguments.preview and not answer["relocated"]:
        raise GameError("\n".join(lines))
    return "\n".join(lines)


def districts(arguments: argparse.Namespace) -> str:
    return format_districts(send("districts"))


def paint_district(arguments: argparse.Namespace) -> str:
    if arguments.at is not None:
        shape = "circle"
        x1, z1 = arguments.at
        x2, z2 = "", ""
        radius = str(arguments.radius if arguments.radius is not None else DEFAULT_BRUSH_RADIUS)
    elif arguments.radius is not None:
        shape = "stroke"
        x1, z1 = arguments.start
        x2, z2 = arguments.end
        radius = str(arguments.radius)
    else:
        shape = "rect"
        x1, z1 = arguments.start
        x2, z2 = arguments.end
        radius = ""

    overwrite_flag = "overwrite" if arguments.overwrite else "preserve"
    mode = "preview" if arguments.preview else "paint"
    answer = send(
        "paint_district",
        shape,
        x1,
        z1,
        x2,
        z2,
        radius,
        arguments.district or "",
        arguments.name or "",
        overwrite_flag,
        mode,
    )
    output = format_paint_district(answer, preview=arguments.preview, extending=bool(arguments.district))
    if not arguments.preview and answer.get("errors"):
        raise GameError(output)
    return output


def erase_district(arguments: argparse.Namespace) -> str:
    if arguments.at is not None:
        mode = "circle"
        x1, z1 = arguments.at
        x2, z2 = "", ""
        radius = str(arguments.radius if arguments.radius is not None else DEFAULT_BRUSH_RADIUS)
    elif arguments.start is not None:
        x1, z1 = arguments.start
        x2, z2 = arguments.end
        if arguments.radius is not None:
            mode = "stroke"
            radius = str(arguments.radius)
        else:
            mode = "rect"
            radius = ""
    else:
        mode = "all"
        x1 = z1 = x2 = z2 = radius = ""

    action = "preview" if arguments.preview else "erase"
    answer = send(
        "erase_district",
        mode,
        arguments.district or "",
        x1,
        z1,
        x2,
        z2,
        radius,
        action,
    )
    output = format_erase_district(answer, preview=arguments.preview)
    if not arguments.preview and answer.get("errors"):
        raise GameError(output)
    return output


def rename_district(arguments: argparse.Namespace) -> str:
    answer = send("rename_district", arguments.district, arguments.name)
    if not answer["found"]:
        raise GameError(answer.get("reason") or f"There is no district '{arguments.district}'.")
    return format_rename_district(answer)


def policies(arguments: argparse.Namespace) -> str:
    category = arguments.category or ""
    answer = send("policies", arguments.district or "", category)
    return format_policies(answer, category_filter=category)


def set_policy(arguments: argparse.Namespace) -> str:
    answer = send("set_policy", arguments.policy, arguments.state, arguments.district or "")
    return format_set_policy(answer)


def set_specialization(arguments: argparse.Namespace) -> str:
    answer = send("set_specialization", arguments.specialization, arguments.district)
    return format_set_specialization(answer)


def terrain(arguments: argparse.Namespace) -> str:
    if arguments.at is not None:
        answer = send("terrain", "point", arguments.at[0], arguments.at[1], "", "", "")
    elif arguments.start is not None:
        answer = send("terrain", "line", arguments.start[0], arguments.start[1], arguments.end[0], arguments.end[1], "")
    else:
        width = arguments.width if arguments.width is not None else DEFAULT_TERRAIN_AREA_WIDTH
        answer = send("terrain", "area", arguments.centre[0], arguments.centre[1], "", "", width)
    return format_terrain(answer)


def terraform(arguments: argparse.Namespace) -> str:
    mode = arguments.mode
    if mode in SOIL_MODES:
        shape = x1 = z1 = x2 = z2 = radius = height_or_delta = end_height = ""
        force_flag = "safe"
    else:
        if arguments.at is not None:
            shape = "circle"
            x1, z1 = arguments.at
            x2, z2 = "", ""
            radius = str(arguments.radius if arguments.radius is not None else DEFAULT_TERRAFORM_RADIUS)
        elif arguments.radius is not None:
            shape = "stroke"
            x1, z1 = arguments.start
            x2, z2 = arguments.end
            radius = str(arguments.radius)
        else:
            shape = "rect"
            x1, z1 = arguments.start
            x2, z2 = arguments.end
            radius = ""

        if mode == "level":
            height_or_delta = "" if arguments.height is None else str(arguments.height)
            end_height = ""
        elif mode in ("raise", "lower"):
            height_or_delta = str(arguments.delta)
            end_height = ""
        elif mode == "soften":
            passes = arguments.passes if arguments.passes is not None else DEFAULT_SOFTEN_PASSES
            height_or_delta = str(passes)
            end_height = ""
        else:  # slope
            height_or_delta = "" if arguments.start_height is None else str(arguments.start_height)
            end_height = "" if arguments.end_height is None else str(arguments.end_height)
        force_flag = "force" if arguments.force else "safe"

    action = "preview" if arguments.preview else "apply"
    answer = send(
        "terraform",
        mode,
        shape,
        x1,
        z1,
        x2,
        z2,
        radius,
        height_or_delta,
        end_height,
        force_flag,
        action,
    )
    output = format_terraform(answer, preview=arguments.preview)
    if not arguments.preview and not answer.get("applied") and answer.get("errors"):
        raise GameError(output)
    return output


def tree_types(arguments: argparse.Namespace) -> str:
    return format_tree_types(send("tree_types"))


def plant_trees(arguments: argparse.Namespace) -> str:
    if arguments.at is not None and arguments.radius is None:
        shape = "single"
        x1, z1 = arguments.at
        x2, z2 = "", ""
        radius = ""
        spacing = ""
    elif arguments.at is not None:
        shape = "circle"
        x1, z1 = arguments.at
        x2, z2 = "", ""
        radius = str(arguments.radius)
        spacing = str(arguments.spacing if arguments.spacing is not None else DEFAULT_TREE_SPACING)
    elif arguments.radius is not None:
        shape = "stroke"
        x1, z1 = arguments.start
        x2, z2 = arguments.end
        radius = str(arguments.radius)
        spacing = str(arguments.spacing if arguments.spacing is not None else DEFAULT_TREE_SPACING)
    else:
        shape = "rect"
        x1, z1 = arguments.start
        x2, z2 = arguments.end
        radius = ""
        spacing = str(arguments.spacing if arguments.spacing is not None else DEFAULT_TREE_SPACING)

    action = "preview" if arguments.preview else "plant"
    answer = send(
        "plant_trees",
        arguments.tree_type or "",
        shape,
        x1,
        z1,
        x2,
        z2,
        radius,
        spacing,
        action,
    )
    output = format_plant_trees(answer, preview=arguments.preview)
    if not arguments.preview and not answer.get("planted") and answer.get("errors"):
        raise GameError(output)
    return output


def remove_trees(arguments: argparse.Namespace) -> str:
    if arguments.at is not None:
        shape = "circle"
        x1, z1 = arguments.at
        x2, z2 = "", ""
        radius = str(arguments.radius if arguments.radius is not None else DEFAULT_REMOVE_TREE_RADIUS)
    elif arguments.radius is not None:
        shape = "stroke"
        x1, z1 = arguments.start
        x2, z2 = arguments.end
        radius = str(arguments.radius)
    else:
        shape = "rect"
        x1, z1 = arguments.start
        x2, z2 = arguments.end
        radius = ""

    action = "preview" if arguments.preview else "remove"
    answer = send(
        "remove_trees",
        shape,
        x1,
        z1,
        x2,
        z2,
        radius,
        arguments.tree_type or "",
        action,
    )
    output = format_remove_trees(answer, preview=arguments.preview)
    if not arguments.preview and not answer.get("removed") and answer.get("errors"):
        raise GameError(output)
    return output


def history(arguments: argparse.Namespace) -> str:
    if arguments.points < 1 or arguments.points > MAX_HISTORY_POINTS:
        raise GameError(f"--points must be between 1 and {MAX_HISTORY_POINTS}")
    metrics_csv = ",".join(arguments.metrics) if arguments.metrics else ""
    return format_history(send("history", metrics_csv, arguments.points))


def table(headings: list[str], rows: list[list[str]]) -> list[str]:
    widths = [max(len(cell) for cell in column) for column in zip(headings, *rows)]
    return ["  " + "  ".join(cell.ljust(width) for cell, width in zip(row, widths)).rstrip() for row in [headings, *rows]]


COMMANDS = {
    "stats": stats,
    "map": map_overview,
    "look": look,
    "find": find,
    "buildings": buildings,
    "zones": zones,
    "problems": problems,
    "info": info,
    "demand": demand,
    "economy": economy,
    "inspect": inspect_object,
    "transit_lines": transit_lines,
    "districts": districts,
    "policies": policies,
    "terrain": terrain,
    "history": history,
    "create_transit_line": create_transit_line,
    "set_transit_line": set_transit_line,
    "delete_transit_line": delete_transit_line,
    "paint_district": paint_district,
    "erase_district": erase_district,
    "rename_district": rename_district,
    "set_policy": set_policy,
    "set_specialization": set_specialization,
    "terraform": terraform,
    "tree_types": tree_types,
    "plant_trees": plant_trees,
    "remove_trees": remove_trees,
    "advance_time": advance_time,
    "network_types": network_types,
    "build_network": build_network,
    "upgrade_network": upgrade_network,
    "reverse_road": reverse_road,
    "set_junction": set_junction,
    "priority_road": priority_road,
    "building_types": building_types,
    "place_building": place_building,
    "switch_building": switch_building,
    "empty_building": empty_building,
    "allow_intercity_trains": allow_intercity_trains,
    "relocate_building": relocate_building,
    "bulldoze": bulldoze,
    "zone_types": zone_types,
    "zone": zone,
    "buy_tile": buy_tile,
    "set_tax": set_tax,
    "set_budget": set_budget,
    "loan": loan,
}


def main() -> int:
    arguments = parse_arguments()
    ended = bailout_record()
    if ended:
        print(
            f"Error: The run has ended because the game offered a bailout on {ended['date']} "
            f"(money: {format_money(ended['money_cents'])}, population: {ended['population']:,}). "
            "No further game commands can run.",
            file=sys.stderr,
        )
        return 1
    handler = COMMANDS[arguments.command]
    exit_code = 0
    try:
        print(handler(arguments))
    except GameError as error:
        print(f"Error: {error}", file=sys.stderr)
        exit_code = 1
    if handler is not problems and not bailout_record():
        report_problem_changes()
    return exit_code


def report_problem_changes() -> None:
    try:
        lines = problem_changes()
    except GameError:
        return
    if lines:
        print("\n" + "\n".join(lines))


if __name__ == "__main__":
    sys.exit(main())
