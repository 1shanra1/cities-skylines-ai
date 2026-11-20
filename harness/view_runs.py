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
    "build_network": "road", "zone": "zone", "place_building": "building", "advance_time": "time",
    "look": "look", "map": "look", "stats": "check", "problems": "check", "electricity": "check",
    "water": "check", "demand": "check", "find": "check", "zones": "check", "network_types": "learn",
    "building_types": "learn", "zone_types": "learn", "--help": "learn", "-h": "learn",
}
BUILDING_CATEGORIES = ("road", "zone", "building")
CATEGORY_PRIORITY = ("time", "look", "check", "learn")
AGY_SHELL_TOOLS = {"run_command", "bash", "shell"}
AGY_FILE_TOOLS = {
    "read_file": "Read", "view_file": "Read",
    "write_file": "Write", "write_to_file": "Write",
    "edit_file": "Edit", "replace_file_content": "Edit", "multi_replace_file_content": "Edit",
}


def run_ids() -> list[str]:
    return sorted((folder.name for folder in RUNS.iterdir() if (folder / "transcript.jsonl").exists()), reverse=True)


def read_run(run_id: str) -> dict:
    return parse_run(run_id, (RUNS / run_id / "transcript.jsonl").stat().st_mtime_ns)


@lru_cache(maxsize=64)
def parse_run(run_id: str, modified: int) -> dict:
    folder = RUNS / run_id
    details = json.loads((folder / "run.json").read_text())
    goal = details["task"].split(TASK_DIVIDER)[-1].strip()
    run = {
        "id": run_id,
        "started": details["started"],
        "model": details.get("model"),
        "title": first_sentence(goal),
        "task": details["task"],
        "system_prompt": details.get("system_prompt"),
        "duration_seconds": None,
        "steps": [],
        "images": [],
    }
    events = list(transcript_events(folder / "transcript.jsonl"))
    is_agy = details.get("agent") == "agy" or any(
        event.get("event") in ("init", "step_update", "result") for event in events
    )
    if is_agy:
        read_agy_transcript(events, run, folder)
    else:
        read_claude_transcript(events, run)
    follow_city(run, details["task"])
    return run


def read_claude_transcript(events: list[dict], run: dict) -> None:
    workspace, first_moment, report, waiting = "", None, None, {}
    for event in events:
        moment = parse_moment(event.get("timestamp"))
        first_moment = first_moment or moment
        elapsed = round((moment - first_moment).total_seconds()) if moment else None
        if event.get("subtype") == "init":
            workspace = event["cwd"]
        if event.get("type") == "result":
            run["duration_seconds"] = round(event["duration_ms"] / 1000)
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
    mark_report(run, report)


def mark_report(run: dict, report: str | None) -> None:
    notes = [step for step in run["steps"] if step["kind"] == "note"]
    if report and notes and notes[-1]["text"].strip() == report.strip():
        notes[-1]["kind"] = "report"


def read_agy_transcript(events: list[dict], run: dict, folder: Path) -> None:
    workspace, first_moment, elapsed_total, last_at, report = "", None, 0.0, 0, None
    counted_steps, emitted_notes, text_buffers, tool_steps = set(), set(), {}, {}

    for event in events:
        kind = event.get("event")
        payload = agy_payload(event, kind)
        moment = parse_moment(event.get("timestamp") or payload.get("timestamp"))
        first_moment = first_moment or moment

        if kind == "init":
            workspace = payload.get("cwd") or ""
            continue
        if kind == "result":
            if payload.get("duration_seconds") is not None:
                run["duration_seconds"] = round(float(payload["duration_seconds"]))
            report = payload.get("response") or payload.get("result")
            continue
        if kind != "step_update":
            continue

        step_index = payload.get("step_index")
        state = payload.get("state")
        if moment is not None and first_moment is not None:
            at = round((moment - first_moment).total_seconds())
        else:
            if state == "DONE" and step_index not in counted_steps:
                counted_steps.add(step_index)
                elapsed_total += float(payload.get("duration_seconds") or 0)
            at = round(elapsed_total)
        last_at = at

        step_type = payload.get("step_type")
        if step_type == "agent_response":
            if isinstance(payload.get("text_delta"), str) and payload["text_delta"]:
                text_buffers[step_index] = text_buffers.get(step_index, "") + payload["text_delta"]
            if isinstance(payload.get("text"), str) and payload["text"]:
                text_buffers[step_index] = payload["text"]
            if state == "DONE" and step_index not in emitted_notes:
                emitted_notes.add(step_index)
                text = text_buffers.pop(step_index, "")
                if text.strip():
                    run["steps"].append({"kind": "note", "at": at, "text": text})
        elif step_type == "tool":
            existing = tool_steps.get(step_index)
            if existing is None:
                existing = {}
                tool_steps[step_index] = existing
                run["steps"].append(existing)
            prior_images = existing.get("images") or []
            updated = agy_tool_step(payload, workspace, folder, run, at, state == "DONE", prior_images)
            existing.clear()
            existing.update(updated)

    for text in text_buffers.values():
        if text.strip():
            run["steps"].append({"kind": "note", "at": last_at, "text": text})

    mark_report(run, report)
    if report and report.strip() and not any(step["kind"] == "report" for step in run["steps"]):
        final_at = run["duration_seconds"] if run["duration_seconds"] is not None else last_at
        run["steps"].append({"kind": "report", "at": final_at, "text": report})


def agy_payload(event: dict, kind: str | None) -> dict:
    nested = event.get(kind) if kind else None
    return nested if isinstance(nested, dict) else event


def agy_tool_step(
    payload: dict, workspace: str, folder: Path, run: dict, at: int, done: bool, prior_images: list[str]
) -> dict:
    info = payload.get("tool_info") if isinstance(payload.get("tool_info"), dict) else {}
    tool_name = payload.get("tool_name") or info.get("tool_name") or info.get("name") or payload.get("name") or "tool"
    params = agy_tool_params(info, payload)
    output, failed = agy_tool_result(info, payload)

    if tool_name in AGY_SHELL_TOOLS:
        command_text = params.get("CommandLine") or params.get("command") or params.get("cmd") or ""
        commands = split_commands(str(command_text), workspace)
        return {
            "kind": "command", "commands": commands, "category": command_category(commands),
            "at": at, "output": output, "failed": failed,
        }

    if tool_name in AGY_FILE_TOOLS:
        action = AGY_FILE_TOOLS[tool_name]
        raw_path = str(
            params.get("Path") or params.get("AbsolutePath") or params.get("TargetFile")
            or params.get("file_path") or params.get("path") or ""
        )
        rel_name = workspace_relative(raw_path, workspace, folder, run["id"])
        images = list(prior_images)
        if action == "Read" and not images and done:
            images = attach_workspace_image(rel_name, raw_path, workspace, folder, run)
        return {
            "kind": "file", "action": action, "name": rel_name,
            "written": agy_written_text(params), "at": at, "output": output, "failed": failed, "images": images,
        }

    return {
        "kind": "command", "commands": [agy_other_command(tool_name, params)],
        "category": "other", "at": at, "output": output, "failed": failed,
    }


def agy_tool_params(info: dict, payload: dict) -> dict:
    raw = (
        info.get("parameters") or info.get("call") or info.get("args")
        or info.get("arguments") or payload.get("parameters") or {}
    )
    if isinstance(raw, str):
        try:
            raw = json.loads(raw)
        except json.JSONDecodeError:
            return {}
    return raw if isinstance(raw, dict) else {}


def agy_tool_result(info: dict, payload: dict) -> tuple[str, bool]:
    raw_result = info.get("result")
    if raw_result is None:
        raw_result = info.get("output") if info.get("output") is not None else payload.get("output")
    error = info.get("error") or payload.get("error")
    exit_code = info.get("exit_code")
    output = ""

    if isinstance(raw_result, dict):
        error = error or raw_result.get("error")
        if exit_code is None:
            exit_code = raw_result.get("exit_code")
        output = str(raw_result.get("output") or raw_result.get("stdout") or raw_result.get("content") or "")
        stderr = str(raw_result.get("stderr") or "")
        if stderr and stderr not in output:
            output = f"{output}\n{stderr}".strip() if output else stderr
    elif raw_result is not None:
        output = str(raw_result)

    if isinstance(error, dict):
        error_text = str(error.get("message") or json.dumps(error))
    else:
        error_text = str(error) if error else ""

    failed = bool(error_text) or bool(payload.get("is_error")) or bool(info.get("is_error")) or (exit_code not in (None, 0))
    if error_text and error_text not in output:
        output = f"{output}\n{error_text}".strip() if output else error_text
    return output, failed


def agy_written_text(params: dict) -> str | None:
    for key in ("Content", "CodeContent", "content", "Replacement", "ReplacementContent", "new_string"):
        if isinstance(params.get(key), str):
            return params[key]
    chunks = params.get("ReplacementChunks")
    if isinstance(chunks, list):
        pieces = [chunk["ReplacementContent"] for chunk in chunks if isinstance(chunk, dict) and isinstance(chunk.get("ReplacementContent"), str)]
        return "\n---\n".join(pieces) if pieces else None
    return None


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


def attach_workspace_image(rel_name: str, raw_path: str, workspace: str, folder: Path, run: dict) -> list[str]:
    suffix = Path(rel_name or raw_path).suffix.lower()
    if suffix not in IMAGE_TYPES:
        return []
    candidates = [
        folder / "workspace" / rel_name,
        LIVE_RUNS / run["id"] / "workspace" / rel_name,
    ]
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


def follow_city(run: dict, task: str) -> None:
    city, steps = {}, []
    read_city_facts(task, city)
    for step in run["steps"]:
        output = step.get("output") or ""
        read_city_facts(output, city)
        step["city"] = dict(city)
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
    return text.split("\n")[0].split(". ")[0].rstrip(".")


def tool_step(block: dict, workspace: str) -> dict:
    given = block["input"]
    if block["name"] == "Bash":
        commands = split_commands(given.get("command", ""), workspace)
        return {"kind": "command", "commands": commands, "category": command_category(commands)}
    return {
        "kind": "file",
        "action": block["name"],
        "name": given.get("file_path", "").removeprefix(workspace + "/"),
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
def thumbnail(run_id: str, index: int, modified: int) -> bytes:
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
        "thumbnail": f"/thumbnails/{run['id']}/{last_image}" if last_image >= 0 else None,
    }


def asset_names() -> set[str]:
    return {asset.name for asset in ASSETS.iterdir() if asset.suffix in ASSET_TYPES}


def run_page(run: dict) -> dict:
    return {key: value for key, value in run.items() if key != "images"} | {"live": still_running(run)}


def still_running(run: dict) -> bool:
    last_written = (RUNS / run["id"] / "transcript.jsonl").stat().st_mtime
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
        elif len(parts) == 3 and parts[0] in ("images", "thumbnails") and parts[1] in known and parts[2].isdigit():
            run, index = read_run(parts[1]), int(parts[2])
            if index >= len(run["images"]):
                self.send_error(404)
            elif parts[0] == "images":
                self.reply(*run["images"][index])
            else:
                modified = (RUNS / parts[1] / "transcript.jsonl").stat().st_mtime_ns
                self.reply("image/jpeg", thumbnail(parts[1], index, modified))
        else:
            self.send_error(404)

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
    print(f"Runs viewer: http://localhost:{PORT}")
    ThreadingHTTPServer(("127.0.0.1", PORT), Viewer).serve_forever()
