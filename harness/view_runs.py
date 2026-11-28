import argparse
import base64
import io
import json
import re
import time
from collections import Counter
from datetime import datetime
from functools import lru_cache
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from PIL import Image, ImageOps

REPOSITORY = Path(__file__).resolve().parent.parent
RUNS = REPOSITORY / "runs"
PAGE = Path(__file__).with_name("viewer.html")
ASSETS = Path(__file__).with_name("viewer_assets")
ASSET_TYPES = {".png": "image/png", ".svg": "image/svg+xml"}
PORT = 8765
TASK_DIVIDER = "\n---\n"
THUMBNAIL_PIXELS = 160
QUIET_SECONDS = 600
MAX_NOTE_BYTES = 200_000
CITY_FACTS = {
    "population": re.compile(r"Population: ([\d,]+)"),
    "money": re.compile(r"Money: (\S+)"),
    "date": re.compile(r"(?:In-game date: |Ran from \S+ \S+ to )(\d{4}-\d\d-\d\d)"),
}
MILESTONE = re.compile(r"MILESTONE UNLOCKED: (.+?)\. Reward: (\S+?)\.(?:\s|$)")
GAME_COMMAND = re.compile(r"csai\s+(\S+)")
LIVE_RUNS = Path("/private/tmp/agent-runs")
IMAGE_TYPES = {".png": "image/png", ".jpg": "image/jpeg", ".jpeg": "image/jpeg", ".webp": "image/webp"}
COMMAND_CATEGORIES = {
    "build_network": "road", "upgrade_network": "road", "reverse_road": "road",
    "set_junction": "road", "priority_road": "road",
    "create_transit_line": "road", "set_transit_line": "road", "delete_transit_line": "road",
    "zone": "zone", "paint_district": "zone", "erase_district": "zone", "rename_district": "zone",
    "set_policy": "zone", "set_specialization": "zone",
    "place_building": "building", "switch_building": "building", "empty_building": "building",
    "allow_intercity_trains": "building", "relocate_building": "building", "bulldoze": "building",
    "buy_tile": "building", "terraform": "building", "plant_trees": "building", "remove_trees": "building",
    "set_tax": "building", "set_budget": "building", "loan": "building",
    "advance_time": "time",
    "look": "look", "map": "look",
    "stats": "check", "problems": "check", "info": "check", "electricity": "check",
    "water": "check", "demand": "check", "economy": "check", "find": "check", "zones": "check",
    "buildings": "check", "inspect": "check", "transit_lines": "check", "districts": "check",
    "policies": "check", "terrain": "check", "history": "check",
    "network_types": "learn", "building_types": "learn", "zone_types": "learn", "tree_types": "learn",
    "--help": "learn", "-h": "learn",
}
BUILDING_CATEGORIES = ("road", "zone", "building")
CATEGORY_PRIORITY = ("time", "look", "check", "learn")
AGY_FILE_TOOLS = {"read_file": "Read", "write_file": "Write", "edit_file": "Edit"}
COMMAND_EXIT_CODE = re.compile(r"^Command exited with code (\d+)\.", re.MULTILINE)


def run_ids() -> list[str]:
    return sorted((folder.name for folder in RUNS.iterdir() if (folder / "transcript.jsonl").exists()), reverse=True)


def notes_directory(run_id: str) -> Path | None:
    for candidate in (LIVE_RUNS / run_id / "workspace" / "notes", RUNS / run_id / "workspace" / "notes"):
        if candidate.is_dir():
            return candidate
    return None


def run_mtime_key(run_id: str) -> tuple[int, int, int]:
    folder = RUNS / run_id
    transcript_mtime = (folder / "transcript.jsonl").stat().st_mtime_ns
    run_json_path = folder / "run.json"
    run_json_mtime = run_json_path.stat().st_mtime_ns if run_json_path.is_file() else 0
    notes_mtime = 0
    notes_dir = notes_directory(run_id)
    if notes_dir is not None:
        for path in notes_dir.rglob("*"):
            if path.is_file():
                notes_mtime = max(notes_mtime, path.stat().st_mtime_ns)
    return transcript_mtime, notes_mtime, run_json_mtime


def read_run(run_id: str) -> dict:
    return parse_run(run_id, run_mtime_key(run_id))


def read_notes_files(run_id: str) -> list[dict]:
    notes_dir = notes_directory(run_id)
    if notes_dir is None:
        return []
    files = []
    for path in sorted(notes_dir.rglob("*")):
        if not path.is_file():
            continue
        rel = path.relative_to(notes_dir)
        if any(part.startswith(".") for part in rel.parts):
            continue
        if path.suffix.lower() in IMAGE_TYPES:
            continue
        try:
            raw = path.read_bytes()
            if len(raw) > MAX_NOTE_BYTES:
                text = raw[:MAX_NOTE_BYTES].decode("utf-8", errors="replace") + "\n\n… (truncated)"
            else:
                text = raw.decode("utf-8")
        except UnicodeDecodeError:
            continue
        updated = datetime.fromtimestamp(path.stat().st_mtime).isoformat(timespec="seconds")
        files.append({"path": rel.as_posix(), "content": text, "updated": updated})
    return files


def is_note_path(rel_name: str) -> bool:
    normalized = (rel_name or "").lstrip("./")
    return normalized.startswith("notes/")


@lru_cache(maxsize=256)
def parse_run(run_id: str, modified: tuple[int, int, int]) -> dict:
    folder = RUNS / run_id
    details = json.loads((folder / "run.json").read_text())
    goal = details["task"].split(TASK_DIVIDER)[-1].strip()
    sessions = details.get("sessions") or []
    run = {
        "id": run_id,
        "started": details["started"],
        "model": details.get("model"),
        "title": first_sentence(goal),
        "task": details["task"],
        "system_prompt": details.get("system_prompt"),
        "duration_seconds": None,
        "sessions_count": max(1, len(sessions)),
        "notes_files": read_notes_files(run_id),
        "steps": [],
        "images": [],
    }
    events = list(transcript_events(folder / "transcript.jsonl"))
    if details.get("agent") == "agy":
        read_agy_transcript(events, run, folder)
    else:
        read_claude_transcript(events, run)
    follow_city(run, details["task"])
    return run


def read_claude_transcript(events: list[dict], run: dict) -> None:
    workspace, session_start, elapsed_offset, last_elapsed, total_duration = "", None, 0.0, 0, 0.0
    has_duration = False
    report, waiting = None, {}
    for event in events:
        if event.get("csai_event") == "session_resumed":
            mark_report(run, report)
            report = None
            waiting.clear()
            elapsed_offset = float(last_elapsed)
            session_start = None
            run["steps"].append({
                "kind": "session",
                "at": last_elapsed,
                "session": event.get("session", 2),
                "fresh_context": bool(event.get("fresh_context")),
                "timestamp": event.get("timestamp", ""),
            })
            continue
        moment = parse_moment(event.get("timestamp"))
        if moment is not None:
            session_start = session_start or moment
            elapsed = round(elapsed_offset + (moment - session_start).total_seconds())
            last_elapsed = elapsed
        else:
            elapsed = last_elapsed
        if event.get("subtype") == "init":
            workspace = event["cwd"]
        if event.get("type") == "result":
            dur = event.get("duration_ms")
            if dur is not None:
                total_duration += dur / 1000.0
                has_duration = True
                run["duration_seconds"] = round(total_duration)
            report = event.get("result")
        for block in message_blocks(event):
            if block["type"] == "text" and block["text"].strip():
                run["steps"].append({"kind": "note", "at": elapsed, "text": block["text"]})
            if block["type"] == "tool_use":
                step = tool_step(block, workspace) | {"at": elapsed}
                waiting[block["id"]] = step
                run["steps"].append(step)
            if block["type"] == "tool_result" and block["tool_use_id"] in waiting:
                attach_result(waiting.pop(block["tool_use_id"]), block, run)
    if not has_duration:
        run["duration_seconds"] = None
    mark_report(run, report)


def mark_report(run: dict, report: str | None) -> None:
    notes = [step for step in run["steps"] if step["kind"] == "note"]
    if report and notes and notes[-1]["text"].strip() == report.strip():
        notes[-1]["kind"] = "report"


def read_agy_transcript(events: list[dict], run: dict, folder: Path) -> None:
    workspace, elapsed_total, session_elapsed, last_at = "", 0.0, 0.0, 0
    total_duration = 0.0
    has_duration = False
    session_num = 1
    seen_convs: set[str] = set()
    report = None
    counted_steps, note_steps, tool_steps = set(), {}, {}

    def flush_agy_session(final_report: str | None) -> None:
        note_steps.clear()
        if final_report and final_report.strip():
            notes = [step for step in run["steps"] if step["kind"] == "note"]
            if notes and final_report.strip().endswith(notes[-1]["text"].strip()):
                notes[-1]["kind"] = "report"
            else:
                final_at = round(total_duration) if has_duration else last_at
                run["steps"].append({"kind": "report", "at": final_at, "text": final_report})

    for event in events:
        if event.get("csai_event") == "session_resumed":
            flush_agy_session(report)
            report = None
            session_elapsed = 0.0
            session_num = int(event.get("session") or (session_num + 1))
            counted_steps.clear()
            tool_steps.clear()
            run["steps"].append({
                "kind": "session",
                "at": last_at,
                "session": session_num,
                "fresh_context": bool(event.get("fresh_context")),
                "timestamp": event.get("timestamp", ""),
            })
            continue

        kind = event.get("event")
        if kind == "init":
            workspace = event["init"].get("cwd", "")
        elif kind == "result":
            result = event["result"]
            conv_id = result.get("conversation_id") or ""
            if result.get("duration_seconds") is not None:
                # agy reports cumulative wall time since conversation creation on resumed
                # conversations, which includes any multi-hour pause between sessions.
                if conv_id and conv_id in seen_convs:
                    total_duration += session_elapsed
                else:
                    total_duration += float(result["duration_seconds"])
                if conv_id:
                    seen_convs.add(conv_id)
                has_duration = True
                run["duration_seconds"] = round(total_duration)
            report = result.get("response")
        elif kind == "step_update":
            update = event["step_update"]
            step_index = update["step_index"]
            state = update.get("state")
            done = state == "DONE"
            aborted = state in ("ERROR", "CANCELED", "FAILED")
            if done and step_index not in counted_steps:
                counted_steps.add(step_index)
                step_dur = float(update.get("duration_seconds") or 0)
                elapsed_total += step_dur
                session_elapsed += step_dur
            at = round(elapsed_total)
            last_at = at

            step_type = update.get("step_type")
            if step_type == "agent_response":
                if aborted:
                    dropped = note_steps.pop(step_index, None)
                    if dropped is not None and dropped in run["steps"]:
                        run["steps"].remove(dropped)
                    continue
                if delta := update.get("text_delta"):
                    existing = note_steps.get(step_index)
                    if existing is None:
                        existing = {"kind": "note", "at": at, "text": delta}
                        note_steps[step_index] = existing
                        run["steps"].append(existing)
                    else:
                        existing["text"] += delta
                if done:
                    existing = note_steps.pop(step_index, None)
                    if existing is not None:
                        if not existing["text"].strip():
                            run["steps"].remove(existing)
                        else:
                            existing["at"] = at
            elif step_type == "tool":
                existing = tool_steps.get(step_index)
                if existing is None:
                    existing = {}
                    tool_steps[step_index] = existing
                    run["steps"].append(existing)
                prior_images = existing.get("images") or []
                existing.clear()
                existing.update(
                    agy_tool_step(update, workspace, folder, run, at, done, prior_images, session_num, step_index)
                )

    flush_agy_session(report)


def agy_tool_step(
    update: dict,
    workspace: str,
    folder: Path,
    run: dict,
    at: int,
    done: bool,
    prior_images: list[str],
    session_num: int,
    step_index: int,
) -> dict:
    tool_name = update["tool_name"]
    info = update.get("tool_info") or {}
    params = info.get("parameters") or {}
    output, failed = agy_tool_result(tool_name, info)

    if tool_name == "run_command":
        commands = split_commands(params.get("CommandLine", ""), workspace)
        return {
            "kind": "command", "commands": commands, "category": command_category(commands),
            "at": at, "output": output, "failed": failed,
        }

    if tool_name in AGY_FILE_TOOLS:
        action = AGY_FILE_TOOLS[tool_name]
        raw_path = params.get("Path", "")
        rel_name = workspace_relative(raw_path, workspace, folder, run["id"])
        images = list(prior_images)
        if action == "Read" and not images and done:
            images = attach_workspace_image(rel_name, raw_path, workspace, folder, run, session_num, step_index)
        return {
            "kind": "file", "action": action, "name": rel_name,
            "is_note_file": is_note_path(rel_name),
            "written": params.get("Content") or params.get("Replacement"),
            "at": at, "output": output, "failed": failed, "images": images,
        }

    return {
        "kind": "command", "commands": [agy_other_command(tool_name, params)],
        "category": "other", "at": at, "output": output, "failed": failed,
    }


def agy_tool_result(tool_name: str, info: dict) -> tuple[str, bool]:
    output = info.get("output") or ""
    error = info.get("error")
    error_text = error.get("message", "") if isinstance(error, dict) else (str(error) if error else "")
    exit_match = COMMAND_EXIT_CODE.search(output) if tool_name == "run_command" else None
    failed = bool(error_text) or (exit_match is not None and int(exit_match.group(1)) != 0)
    if error_text and error_text not in output:
        output = f"{output}\n{error_text}".strip() if output else error_text
    return output, failed


def agy_other_command(tool_name: str, params: dict) -> str:
    if not params:
        return tool_name
    rendered = ", ".join(f"{key}={value}" for key, value in list(params.items())[:3])
    return f"{tool_name} ({rendered})"


def workspace_relative(raw_path: str, workspace: str, folder: Path, run_id: str) -> str:
    prefixes = [
        workspace.rstrip("/") + "/" if workspace else "",
        str(folder / "workspace") + "/",
        str(LIVE_RUNS / run_id / "workspace") + "/",
    ]
    for prefix in prefixes:
        if prefix and raw_path.startswith(prefix):
            return raw_path.removeprefix(prefix)
    return raw_path


def attach_workspace_image(
    rel_name: str,
    raw_path: str,
    workspace: str,
    folder: Path,
    run: dict,
    session_num: int | None = None,
    step_index: int | None = None,
) -> list[str]:
    suffix = Path(rel_name or raw_path).suffix.lower()
    if suffix not in IMAGE_TYPES:
        return []
    candidates = []
    if session_num is not None and step_index is not None:
        candidates.append(folder / "viewed-images" / f"s{session_num}-step-{step_index}{suffix}")
    candidates.extend([
        folder / "workspace" / rel_name,
        LIVE_RUNS / run["id"] / "workspace" / rel_name,
    ])
    if raw_path:
        path = Path(raw_path)
        if not path.is_absolute() and workspace:
            path = Path(workspace) / path
        candidates.append(path)
    for candidate in candidates:
        if candidate.is_file():
            run["images"].append((IMAGE_TYPES[suffix], candidate.read_bytes()))
            return [f"/images/{run['id']}/{len(run['images']) - 1}"]
    return []


ZONE_SHORT_NAMES = {
    "Low Density Residential Zone": "Low Res",
    "High Density Residential Zone": "High Res",
    "Low Density Commercial Zone": "Low Com",
    "High Density Commercial Zone": "High Com",
    "Industrial Zone": "Industrial",
    "Office Zone": "Office",
    "unzoned": "Unzoned",
}

RE_BUILT_BUILDING = re.compile(r"^Built (.+?) as building \d+ .*?for ₡([\d,]+)", re.MULTILINE)
RE_BUILT_NETWORK = re.compile(r"^Built (.+?)(?: \([^)]+\))? for ₡([\d,]+)\.", re.MULTILINE)
RE_UPGRADED_NET = re.compile(r"^Upgraded .*? to ([^.\n]+?)(?: for ₡([\d,]+))?\.", re.MULTILINE)
RE_BULLDOZED = re.compile(r"^Bulldozed (.+?) \((building|segment)\b", re.MULTILINE)
RE_ZONED_CELLS = re.compile(r"^Changed (\d+) cells? from .+? to (.+?)\.", re.MULTILINE)
RE_RAN_TIME = re.compile(r"^Ran from (\d{4}-\d\d-\d\d \d\d:\d\d) to (\d{4}-\d\d-\d\d \d\d:\d\d)", re.MULTILINE)
RE_SET_TAX = re.compile(r"^Set (.+?) tax from \d+% to (\d+)%\.", re.MULTILINE)
RE_SET_BUDGET = re.compile(r"^Set (.+?) budget from \d+% to (\d+)%\.", re.MULTILINE)
RE_BOUGHT_TILE = re.compile(r"^Bought tile .*? for ₡([\d,]+)", re.MULTILINE)
RE_DISTRICT_CREATED = re.compile(r"^(?:Created|Painted) .*?district '([^']+)'", re.MULTILINE)
RE_DISTRICT_SPEC = re.compile(r"^Set .*?specialization .*? to ([^.\n]+)", re.MULTILINE)
RE_POLICY_SET = re.compile(r"^(Enabled|Disabled) policy ([^.\n]+)", re.MULTILINE)
RE_TRANSIT_LINE = re.compile(r"^(Created|Updated|Deleted) (\w+) line '([^']+)'", re.MULTILINE)
RE_JUNCTION_CTRL = re.compile(r"^(?:Turned traffic lights|Added stop sign|Removed stop sign|Enabled Priority Road|Disabled Priority Road)", re.MULTILINE)
RE_TREES = re.compile(r"^(Planted|Removed) (\d+) trees?", re.MULTILINE)
RE_PREVIEW = re.compile(r"^Preview of ([^:(\n]+?)(?:\s+(?:at|from)\b|:|\s*\()", re.MULTILINE)
RE_SAVED_PNG = re.compile(r"^Saved .*/([^/\s]+\.png)\b", re.MULTILINE)
RE_LOOK_VIEW = re.compile(r"--view\s+([a-z0-9_-]+)")
RE_ADVANCE_ARG = re.compile(r"\bcsai\s+advance_time\s+([\d.]+)")
RE_NEW_ALERT = re.compile(r"^\s*new\s+.*?\((major|fatal)\):\s*(\d+)", re.MULTILINE)
RE_CASHFLOW = re.compile(r"Cashflow:\s*([+-]?₡[\d,]+/week)")
RE_SHELL_NOTE_WRITE = re.compile(r"(?:>>?|\btee(?:\s+-a)?)\s+['\"]?\.?/?(notes/[^\s'\"<>|;&]+)")


def clean_note_preview(text: str | None, max_len: int = 120) -> str:
    if not text:
        return ""
    snippets: list[str] = []
    for raw_line in text.splitlines():
        line = raw_line.strip()
        if not line or set(line) <= set("-=|_:` "):
            continue
        if line.startswith("<<") or line in ("EOF", "E", "END"):
            continue
        line = re.sub(r"^#+\s*", "", line)
        line = re.sub(r"^[-*•]\s*", "", line)
        line = line.replace("**", "").replace("`", "").strip()
        if not line:
            continue
        snippets.append(line)
        if sum(len(s) for s in snippets) >= max_len:
            break
    joined = " — ".join(snippets[:2])
    if len(joined) > max_len:
        return joined[: max_len - 1].rstrip() + "…"
    return joined


def _extract_shell_note_snippet(raw_cmds: str) -> tuple[str | None, str]:
    match = RE_SHELL_NOTE_WRITE.search(raw_cmds)
    if not match:
        return None, ""
    note_path = match.group(1)
    lines = raw_cmds.splitlines()
    if len(lines) > 1:
        body_lines = []
        started = False
        for ln in lines:
            if not started:
                if note_path in ln:
                    started = True
                continue
            stripped = ln.strip()
            if stripped in ("EOF", "E", "END", "'EOF'", '"EOF"'):
                break
            body_lines.append(ln)
        if body_lines:
            return note_path, clean_note_preview("\n".join(body_lines))
    return note_path, ""


def _fmt_counts(counter: Counter, limit: int = 3) -> str:
    parts = []
    for name, count in counter.most_common(limit):
        if count > 1 and not name.endswith("s"):
            parts.append(f"{count} {name}s")
        elif count > 1:
            parts.append(f"{count} {name}")
        else:
            parts.append(name)
    if len(counter) > limit:
        parts.append(f"+{len(counter) - limit} more")
    return ", ".join(parts)


def _parse_money(text: str | None) -> int:
    if not text:
        return 0
    try:
        return int(text.replace(",", ""))
    except ValueError:
        return 0


def summarize_command_step(step: dict) -> dict:
    raw_cmds = "\n".join(step.get("commands") or [])
    output = step.get("output") or ""
    failed = bool(step.get("failed"))
    city = step.get("city") or {}

    # Detect all csai subcommands invoked in this shell step
    subcmds = [m.group(1) for m in GAME_COMMAND.finditer(raw_cmds)]
    unique_subcmds = list(dict.fromkeys(subcmds))

    # Pending live command (no output yet)
    if not output.strip() and not failed:
        if "advance_time" in unique_subcmds:
            m = RE_ADVANCE_ARG.search(raw_cmds)
            days = m.group(1) if m else ""
            return {"text": f"Advancing {days}d…" if days else "Advancing simulation…", "quiet": False, "pending": True}
        if unique_subcmds:
            label = ", ".join(unique_subcmds[:3]).replace("_", " ")
            is_quiet = all(COMMAND_CATEGORIES.get(c) in ("check", "learn", "look") for c in unique_subcmds)
            return {"text": f"Running {label}…", "quiet": is_quiet, "pending": True}
        return {"text": "Running shell command…", "quiet": True, "pending": True}

    beats: list[str] = []
    total_cost = 0
    meta_parts: list[str] = []

    # 1. Buildings placed
    buildings = Counter()
    for name, cost in RE_BUILT_BUILDING.findall(output):
        buildings[name.strip()] += 1
        total_cost += _parse_money(cost)
    if buildings:
        beats.append(f"Placed {_fmt_counts(buildings)}")

    # 2. Networks built (exclude lines already matched as buildings)
    networks = Counter()
    for line in output.splitlines():
        if " as building " in line:
            continue
        m = RE_BUILT_NETWORK.match(line.strip())
        if m:
            networks[m.group(1).strip()] += 1
            total_cost += _parse_money(m.group(2))
    if networks:
        beats.append(f"Built {_fmt_counts(networks)}")

    # 3. Networks upgraded
    upgrades = Counter()
    for new_type, cost in RE_UPGRADED_NET.findall(output):
        upgrades[new_type.strip()] += 1
        total_cost += _parse_money(cost)
    if upgrades:
        beats.append(f"Upgraded to {_fmt_counts(upgrades, 2)}")

    # 4. Zoned cells
    zoned = Counter()
    for cells_s, zone_name in RE_ZONED_CELLS.findall(output):
        short = ZONE_SHORT_NAMES.get(zone_name.strip(), zone_name.strip())
        zoned[short] += int(cells_s)
    if zoned:
        z_parts = [f"{cnt} {z}" for z, cnt in zoned.most_common(3)]
        beats.append("Zoned " + ", ".join(z_parts))

    # 5. Bulldozed
    bulldozed = RE_BULLDOZED.findall(output)
    if bulldozed:
        if len(bulldozed) == 1:
            beats.append(f"Bulldozed {bulldozed[0][0]}")
        else:
            beats.append(f"Bulldozed {len(bulldozed)} items")

    # 6. Districts, specializations, policies
    districts = list(dict.fromkeys(RE_DISTRICT_CREATED.findall(output)))
    if districts:
        beats.append("District " + ", ".join(districts[:2]))
    specs = list(dict.fromkeys(RE_DISTRICT_SPEC.findall(output)))
    if specs:
        beats.append("Specialization " + ", ".join(specs[:2]))
    policies = RE_POLICY_SET.findall(output)
    if policies:
        if len(policies) == 1:
            beats.append(f"{policies[0][0]} policy {policies[0][1]}")
        else:
            beats.append(f"Updated {len(policies)} policies")

    # 7. Transit lines
    transit = RE_TRANSIT_LINE.findall(output)
    if transit:
        if len(transit) == 1:
            verb, mode, name = transit[0]
            beats.append(f"{verb} {mode} line {name}")
        else:
            beats.append(f"Updated {len(transit)} transit lines")

    # 8. Map tiles
    tile_costs = RE_BOUGHT_TILE.findall(output)
    if tile_costs:
        for c in tile_costs:
            total_cost += _parse_money(c)
        beats.append(f"Bought {len(tile_costs)} map tile" + ("s" if len(tile_costs) > 1 else ""))

    # 9. Taxes & budgets
    taxes = RE_SET_TAX.findall(output)
    if taxes:
        rates = {r for _, r in taxes}
        if len(rates) == 1 and len(taxes) > 1:
            beats.append(f"Set taxes to {next(iter(rates))}%")
        elif len(taxes) == 1:
            beats.append(f"Set {taxes[0][0]} tax to {taxes[0][1]}%")
        else:
            beats.append(f"Adjusted {len(taxes)} tax rates")

    budgets = RE_SET_BUDGET.findall(output)
    if budgets:
        if len(budgets) <= 2:
            beats.append("Budget " + ", ".join(f"{svc} {pct}%" for svc, pct in budgets))
        else:
            beats.append(f"Adjusted {len(budgets)} service budgets")

    # 10. Junctions & trees
    j_ops = RE_JUNCTION_CTRL.findall(output)
    if j_ops:
        beats.append(f"Adjusted {len(j_ops)} junction signal" + ("s" if len(j_ops) > 1 else ""))
    trees = RE_TREES.findall(output)
    if trees:
        planted = sum(int(n) for verb, n in trees if verb == "Planted")
        removed = sum(int(n) for verb, n in trees if verb == "Removed")
        if planted:
            beats.append(f"Planted {planted} trees")
        if removed:
            beats.append(f"Removed {removed} trees")

    # 11. Time advance
    ran_matches = RE_RAN_TIME.findall(output)
    if ran_matches:
        start_s, end_s = ran_matches[0][0], ran_matches[-1][1]
        try:
            d0 = datetime.strptime(start_s, "%Y-%m-%d %H:%M")
            d1 = datetime.strptime(end_s, "%Y-%m-%d %H:%M")
            days = max(1, round((d1 - d0).total_seconds() / 86400.0))
            beats.append(f"Advanced {days}d → {end_s.split(' ')[0]}")
        except ValueError:
            beats.append(f"Advanced time → {end_s.split(' ')[0]}")
        if city.get("population"):
            meta_parts.append(f"Pop {city['population']}")
        cf_m = RE_CASHFLOW.findall(output)
        if cf_m:
            meta_parts.append(cf_m[-1].replace("/week", "/wk"))

    # Alerts from new major/fatal problems
    alerts: list[str] = []
    fatal_n = sum(int(n) for sev, n in RE_NEW_ALERT.findall(output) if sev == "fatal")
    major_n = sum(int(n) for sev, n in RE_NEW_ALERT.findall(output) if sev == "major")
    if fatal_n:
        alerts.append(f"{fatal_n} fatal")
    if major_n:
        alerts.append(f"{major_n} major")

    quiet = False
    note_file: str | None = None
    if not beats:
        shell_note_path, shell_note_snip = _extract_shell_note_snippet(raw_cmds)
        if shell_note_path:
            note_file = shell_note_path
            beats.append(f"Took notes: {shell_note_snip}" if shell_note_snip else f"Took notes ({shell_note_path})")
            step["category"] = "journal"
        else:
            quiet = True
            previews = Counter(RE_PREVIEW.findall(output))
            views = [v for v in RE_LOOK_VIEW.findall(raw_cmds) if v != "plain"]
            pngs = RE_SAVED_PNG.findall(output)
            if previews:
                beats.append(f"Previewed {_fmt_counts(previews, 2)}")
            elif views:
                beats.append("Viewed " + ", ".join(dict.fromkeys(v.replace("_", " ") for v in views[:3])))
            elif pngs:
                beats.append("Captured " + ", ".join(pngs[:2]))
            elif unique_subcmds:
                asks_help = "--help" in raw_cmds or " -h" in raw_cmds
                if asks_help and len(unique_subcmds) <= 2:
                    beats.append("Read manual (" + ", ".join(unique_subcmds).replace("_", " ") + ")")
                else:
                    nice = [c.replace("_", " ") for c in unique_subcmds[:4]]
                    suffix = f" +{len(unique_subcmds) - 4}" if len(unique_subcmds) > 4 else ""
                    beats.append("Checked " + ", ".join(nice) + suffix)
            else:
                first_cmd = (step.get("commands") or ["shell"])[0].splitlines()[0].strip()
                beats.append(first_cmd[:72] + ("…" if len(first_cmd) > 72 else ""))

    result: dict = {
        "text": " · ".join(beats[:4]) + (f" (+{len(beats) - 4} more)" if len(beats) > 4 else ""),
        "quiet": quiet,
        "pending": False,
    }
    if note_file:
        result["note_file"] = note_file
    if total_cost > 0:
        result["cost"] = f"₡{total_cost:,}"
    if meta_parts:
        result["meta"] = " · ".join(meta_parts)
    if alerts:
        result["alerts"] = alerts
    return result


def follow_city(run: dict, task: str) -> None:
    city, steps = {}, []
    read_city_facts(task, city)
    disk_notes = {
        f"notes/{entry['path']}": entry["content"]
        for entry in (run.get("notes_files") or [])
        if entry.get("path") and entry.get("content")
    }
    last_note_write_idx: dict[str, int] = {}
    for idx, step in enumerate(run["steps"]):
        if step["kind"] == "file" and step.get("is_note_file") and step.get("action") in ("Write", "Edit"):
            last_note_write_idx[step.get("name") or ""] = idx

    seen_note_writes: dict[str, int] = {}
    for idx, step in enumerate(run["steps"]):
        output = step.get("output") or ""
        read_city_facts(output, city)
        step["city"] = dict(city)
        if step["kind"] == "command":
            step["summary"] = summarize_command_step(step)
        elif step["kind"] == "file" and step.get("is_note_file") and step.get("action") in ("Write", "Edit"):
            name = step.get("name") or "notes/"
            seen_note_writes[name] = seen_note_writes.get(name, 0) + 1
            if not step.get("written") and last_note_write_idx.get(name) == idx and name in disk_notes:
                step["written"] = disk_notes[name]
            if step.get("written"):
                step["note_preview"] = clean_note_preview(step.get("written"))
            else:
                verb = "Started" if seen_note_writes[name] == 1 else "Updated"
                step["note_preview"] = f"{verb} {name}"
        steps.append(step)
        for name, reward in MILESTONE.findall(output):
            steps.append({"kind": "milestone", "at": step["at"], "name": name, "reward": reward, "city": dict(city)})
    run["steps"] = steps
    run["city"] = city


def read_city_facts(text: str, city: dict) -> None:
    for fact, pattern in CITY_FACTS.items():
        found = pattern.findall(text)
        if found:
            city[fact] = found[-1]


def transcript_events(transcript: Path):
    with transcript.open() as lines:
        for line in lines:
            try:
                event = json.loads(line)
            except json.JSONDecodeError:
                continue
            if isinstance(event, dict):
                yield event


def parse_moment(timestamp: str | None) -> datetime | None:
    return datetime.fromisoformat(timestamp.replace("Z", "+00:00")) if timestamp else None


def message_blocks(event: dict) -> list[dict]:
    message = event.get("message")
    content = message.get("content") if isinstance(message, dict) else None
    return [block for block in content if isinstance(block, dict)] if isinstance(content, list) else []


def first_sentence(text: str) -> str:
    line = text.split("\n")[0].split(". ")[0].rstrip(".")
    line = re.sub(r"^#+\s*", "", line)
    return line.replace("`", "").replace("**", "").strip()


def tool_step(block: dict, workspace: str) -> dict:
    given = block["input"]
    if block["name"] == "Bash":
        commands = split_commands(given.get("command", ""), workspace)
        return {"kind": "command", "commands": commands, "category": command_category(commands)}
    rel_name = given.get("file_path", "").removeprefix(workspace + "/")
    return {
        "kind": "file",
        "action": block["name"],
        "name": rel_name,
        "is_note_file": is_note_path(rel_name),
        "written": given.get("content") or given.get("new_string"),
    }


def command_category(commands: list[str]) -> str:
    found = []
    for command in commands:
        called = GAME_COMMAND.search(command)
        if called:
            asks_for_help = "--help" in command or " -h" in command
            found.append("learn" if asks_for_help else COMMAND_CATEGORIES.get(called.group(1), "other"))
    built = Counter(name for name in found if name in BUILDING_CATEGORIES)
    if built:
        return built.most_common(1)[0][0]
    return next((name for name in CATEGORY_PRIORITY if name in found), "other")


def split_commands(line: str, workspace: str) -> list[str]:
    commands, current, quote = [], "", None
    for character in line:
        if quote:
            quote = None if character == quote else quote
        elif character in "\"'":
            quote = character
        elif character == ";":
            commands.append(current.strip())
            current = ""
            continue
        current += character
    commands.append(current.strip())
    return [command for command in commands if command and command != f"cd {workspace}"]


def attach_result(step: dict, block: dict, run: dict) -> None:
    content = block.get("content")
    parts = content if isinstance(content, list) else [{"type": "text", "text": content or ""}]
    step["output"] = "\n".join(part.get("text", "") for part in parts if part.get("type") == "text")
    step["failed"] = bool(block.get("is_error"))
    step["images"] = []
    for part in parts:
        if part.get("type") == "image":
            source = part["source"]
            run["images"].append((source["media_type"], base64.b64decode(source["data"])))
            step["images"].append(f"/images/{run['id']}/{len(run['images']) - 1}")


@lru_cache(maxsize=256)
def thumbnail(run_id: str, index: int, modified: tuple[int, int, int]) -> bytes:
    picture = Image.open(io.BytesIO(parse_run(run_id, modified)["images"][index][1])).convert("RGB")
    small = io.BytesIO()
    ImageOps.fit(picture, (THUMBNAIL_PIXELS, THUMBNAIL_PIXELS)).save(small, "JPEG", quality=82)
    return small.getvalue()


def run_summary(run: dict) -> dict:
    last_image = len(run["images"]) - 1
    return {
        "id": run["id"],
        "started": run["started"],
        "title": run["title"],
        "population": run["city"].get("population"),
        "notes_count": len(run.get("notes_files") or []),
        "sessions_count": run.get("sessions_count", 1),
        "thumbnail": f"/thumbnails/{run['id']}/{last_image}" if last_image >= 0 else None,
    }


def asset_names() -> set[str]:
    if not ASSETS.is_dir():
        return set()
    return {asset.name for asset in ASSETS.iterdir() if asset.suffix in ASSET_TYPES}


VIDEO_FILES = {
    "tile_tour": "tile-tour.mp4",
    "walkthrough": "walkthrough.mp4",
    "evolution_mosaic": "evolution-mosaic.mp4",
    "evolution": "evolution.mp4",
    "traffic_evolution": "traffic-evolution.mp4",
    "checkpoint_3h_walkthrough": "checkpoint-3h-walkthrough.mp4",
    "checkpoint_3h_evolution": "checkpoint-3h-evolution.mp4",
}

ROOT_MOSAICS = [
    ("mosaic-satellite.jpg", "Stitched 4K Satellite Mosaic"),
    ("mosaic-traffic.jpg", "Stitched 4K Traffic Mosaic"),
]
ROOT_MOSAIC_ALLOWED = {filename for filename, _ in ROOT_MOSAICS}

SNAPSHOT_PLATES = [
    ("overhead.jpg", "Overhead View"),
    ("traffic.jpg", "Traffic Heatmap"),
    ("pollution.jpg", "Pollution"),
    ("noise.jpg", "Noise Pollution"),
    ("land_value.jpg", "Land Value"),
    ("transport.jpg", "Public Transport"),
    ("districts.jpg", "Districts"),
]
SNAPSHOT_ALLOWED = {filename for filename, _ in SNAPSHOT_PLATES} | ROOT_MOSAIC_ALLOWED

TELEMETRY_CHART_KEYS = (
    "sample_index",
    "wall_seconds",
    "game_frame",
    "game_date",
    "population",
    "latest_milestone",
    "milestones_passed",
    "owned_tiles",
    "demand_res",
    "demand_com",
    "demand_ind",
    "buildings_res_low",
    "buildings_res_high",
    "buildings_com",
    "buildings_ind",
    "buildings_off",
    "buildings_parks",
    "buildings_unique",
    "buildings_abandoned",
    "births",
    "deaths",
    "traffic_flow_pct",
    "road_congested_segments",
    "road_severe_segments",
    "active_vehicles",
    "parked_vehicles",
    "transit_riders_total",
    "transit_bus_riders",
    "transit_metro_riders",
    "transit_train_riders",
    "transit_lines_total",
    "transit_trips_saved_avg_pct",
    "edu_uneducated",
    "edu_educated",
    "edu_well_educated",
    "edu_highly_educated",
    "edu_elem_cap",
    "edu_elem_need",
    "edu_high_cap",
    "edu_high_need",
    "edu_uni_cap",
    "edu_uni_need",
    "unemployment_pct",
    "vacancy_com_pct",
    "vacancy_ind_pct",
    "vacancy_off_pct",
    "money_cents",
    "cash_delta_cents",
    "income_total_cents",
    "expense_total_cents",
    "loan_debt_cents",
    "import_total",
    "export_total",
    "import_goods",
    "export_goods",
    "avg_level_res",
    "avg_level_com",
    "avg_level_ind",
    "avg_level_off",
    "land_value_avg",
    "happiness_overall",
    "happiness_res",
    "happiness_com",
    "happiness_ind",
    "happiness_off",
    "health_avg",
    "crime_rate",
    "fire_hazard",
    "problems_total",
    "problems_major",
    "sick_count",
    "electricity_capacity_mw",
    "electricity_consumption_mw",
    "electricity_clean_mw",
    "water_capacity",
    "water_consumption",
    "sewage_capacity",
    "sewage_accumulation",
    "garbage_production",
    "incineration_capacity",
    "landfill_capacity",
    "landfill_stored",
    "ground_pollution_pct",
    "drinking_water_pollution_pct",
    "sewage_treatment_pct",
    "noise_pollution_pct",
    "res_buildings_noise_polluted",
    "res_buildings_ground_polluted",
)


def run_videos(run_id: str) -> dict[str, str]:
    folder = RUNS / run_id
    found = {}
    for key, filename in VIDEO_FILES.items():
        path = folder / filename
        if path.is_file():
            found[key] = f"/media/{run_id}/{filename}?v={path.stat().st_mtime_ns}"
    return found


def run_tile_evolution(run_id: str) -> list[dict]:
    tile_dir = RUNS / run_id / "tile-evolution"
    if not tile_dir.is_dir():
        return []
    items: list[dict] = []
    manifest_path = tile_dir / "manifest.json"
    if manifest_path.is_file():
        try:
            manifest = json.loads(manifest_path.read_text())
            for entry in manifest.get("tiles") or []:
                fname = entry.get("file") or ""
                path = tile_dir / fname
                if fname.endswith(".mp4") and path.is_file():
                    items.append({
                        "file": fname,
                        "title": entry.get("title") or fname,
                        "frames": entry.get("frames") or 0,
                        "url": f"/tile-evolution/{run_id}/{fname}?v={path.stat().st_mtime_ns}",
                    })
            if items:
                return items
        except json.JSONDecodeError:
            pass
    for path in sorted(tile_dir.glob("tile_*.mp4")):
        items.append({
            "file": path.name,
            "title": path.stem.replace("_", " ").title(),
            "frames": 0,
            "url": f"/tile-evolution/{run_id}/{path.name}?v={path.stat().st_mtime_ns}",
        })
    return items


def run_snapshots(run_id: str) -> list[dict]:
    run_dir = RUNS / run_id
    snap_dir = run_dir / "snapshots"
    plates = []
    for filename, title in ROOT_MOSAICS:
        path = run_dir / filename
        if path.is_file():
            plates.append({
                "file": filename,
                "title": title,
                "caption": title,
                "url": f"/snapshots/{run_id}/{filename}?v={path.stat().st_mtime_ns}",
            })
    if not snap_dir.is_dir():
        return plates
    captions: dict[str, str] = {}
    manifest_path = snap_dir / "manifest.json"
    if manifest_path.is_file():
        try:
            manifest = json.loads(manifest_path.read_text())
            for item in manifest.get("plates") or []:
                if isinstance(item, dict) and item.get("file"):
                    captions[item["file"]] = item.get("caption") or item.get("title") or item["file"]
        except json.JSONDecodeError:
            pass
    for filename, title in SNAPSHOT_PLATES:
        path = snap_dir / filename
        if path.is_file():
            plates.append({
                "file": filename,
                "title": title,
                "caption": captions.get(filename, title),
                "url": f"/snapshots/{run_id}/{filename}?v={path.stat().st_mtime_ns}",
            })
    return plates


@lru_cache(maxsize=128)
def _read_telemetry_series_cached(run_id: str, telemetry_mtime: int) -> tuple[dict, ...]:
    path = RUNS / run_id / "telemetry.jsonl"
    if not path.is_file():
        return ()
    series = []
    with path.open() as handle:
        for line in handle:
            line = line.strip()
            if not line:
                continue
            try:
                raw = json.loads(line)
            except json.JSONDecodeError:
                continue
            if not isinstance(raw, dict):
                continue
            entry = {k: raw.get(k) for k in TELEMETRY_CHART_KEYS}
            if entry["drinking_water_pollution_pct"] is None and raw.get("water_pollution_pct") is not None:
                entry["drinking_water_pollution_pct"] = raw.get("water_pollution_pct")
            series.append(entry)
    return tuple(series)


def read_telemetry_series(run_id: str) -> list[dict]:
    path = RUNS / run_id / "telemetry.jsonl"
    if not path.is_file():
        return []
    return list(_read_telemetry_series_cached(run_id, path.stat().st_mtime_ns))


def read_run_summary_file(run_id: str) -> dict | None:
    path = RUNS / run_id / "summary.json"
    if not path.is_file():
        return None
    try:
        return json.loads(path.read_text())
    except json.JSONDecodeError:
        return None


def run_page(run: dict) -> dict:
    return {key: value for key, value in run.items() if key != "images"} | {
        "live": still_running(run),
        "videos": run_videos(run["id"]),
        "tile_evolution": run_tile_evolution(run["id"]),
        "snapshots": run_snapshots(run["id"]),
        "telemetry": read_telemetry_series(run["id"]),
        "summary": read_run_summary_file(run["id"]),
    }


def still_running(run: dict) -> bool:
    last_written = (RUNS / run["id"] / "transcript.jsonl").stat().st_mtime
    if (LIVE_RUNS / run["id"]).is_dir():
        return time.time() - last_written < QUIET_SECONDS
    run_json = RUNS / run["id"] / "run.json"
    if run_json.is_file():
        try:
            details = json.loads(run_json.read_text())
            sessions = details.get("sessions") or []
            if sessions and sessions[-1].get("ended"):
                return False
        except json.JSONDecodeError:
            pass
    return run["duration_seconds"] is None and time.time() - last_written < QUIET_SECONDS


class Viewer(BaseHTTPRequestHandler):
    def do_GET(self) -> None:
        parts = [part for part in self.path.split("?")[0].split("/") if part]
        known = run_ids()
        if not parts:
            self.reply("text/html; charset=utf-8", PAGE.read_bytes())
        elif len(parts) == 2 and parts[0] == "assets" and parts[1] in asset_names():
            self.reply(ASSET_TYPES[Path(parts[1]).suffix], (ASSETS / parts[1]).read_bytes())
        elif parts == ["api", "runs"]:
            self.reply_json([run_summary(read_run(run_id)) for run_id in known])
        elif len(parts) == 3 and parts[:2] == ["api", "runs"] and parts[2] in known:
            self.reply_json(run_page(read_run(parts[2])))
        elif len(parts) == 3 and parts[0] == "media" and parts[1] in known and parts[2] in VIDEO_FILES.values():
            media_path = RUNS / parts[1] / parts[2]
            if not media_path.is_file():
                self.send_error(404)
            else:
                self.reply_video(media_path)
        elif len(parts) == 3 and parts[0] == "tile-evolution" and parts[1] in known and parts[2].startswith("tile_") and parts[2].endswith(".mp4") and "/" not in parts[2]:
            media_path = RUNS / parts[1] / "tile-evolution" / parts[2]
            if not media_path.is_file():
                self.send_error(404)
            else:
                self.reply_video(media_path)
        elif len(parts) == 3 and parts[0] == "snapshots" and parts[1] in known and parts[2] in SNAPSHOT_ALLOWED:
            snap_path = (RUNS / parts[1] / parts[2]) if parts[2] in ROOT_MOSAIC_ALLOWED else (RUNS / parts[1] / "snapshots" / parts[2])
            if not snap_path.is_file():
                self.send_error(404)
            else:
                self.reply("image/jpeg", snap_path.read_bytes())
        elif len(parts) == 3 and parts[0] in ("images", "thumbnails") and parts[1] in known and parts[2].isdigit():
            run, index = read_run(parts[1]), int(parts[2])
            if index >= len(run["images"]):
                self.send_error(404)
            elif parts[0] == "images":
                self.reply(*run["images"][index])
            else:
                modified = run_mtime_key(parts[1])
                self.reply("image/jpeg", thumbnail(parts[1], index, modified))
        else:
            self.send_error(404)

    def reply_video(self, path: Path) -> None:
        size = path.stat().st_size
        range_header = self.headers.get("Range")
        if range_header and range_header.startswith("bytes="):
            start_str, _, end_str = range_header[6:].partition("-")
            start = int(start_str) if start_str else 0
            end = int(end_str) if end_str else size - 1
            end = min(end, size - 1)
            if start > end or start >= size:
                self.send_error(416)
                return
            length = end - start + 1
            with path.open("rb") as handle:
                handle.seek(start)
                chunk = handle.read(length)
            self.send_response(206)
            self.send_header("Content-Type", "video/mp4")
            self.send_header("Accept-Ranges", "bytes")
            self.send_header("Content-Range", f"bytes {start}-{end}/{size}")
            self.send_header("Content-Length", str(length))
            self.end_headers()
            self.wfile.write(chunk)
            return
        body = path.read_bytes()
        self.send_response(200)
        self.send_header("Content-Type", "video/mp4")
        self.send_header("Accept-Ranges", "bytes")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def reply_json(self, value) -> None:
        self.reply("application/json", json.dumps(value).encode())

    def reply(self, content_type: str, body: bytes) -> None:
        self.send_response(200)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *arguments) -> None:
        pass


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Serve the Cities: Skylines AI Runs Viewer.")
    parser.add_argument("--host", default="127.0.0.1", help="interface to bind (default 127.0.0.1; use 0.0.0.0 or Tailscale IP for remote access)")
    parser.add_argument("--port", type=int, default=PORT, help=f"port to bind (default {PORT})")
    args = parser.parse_args()
    display_host = "localhost" if args.host in ("127.0.0.1", "0.0.0.0") else args.host
    print(f"Runs viewer: http://{display_host}:{args.port} (bound to {args.host}:{args.port})", flush=True)
    ThreadingHTTPServer((args.host, args.port), Viewer).serve_forever()
