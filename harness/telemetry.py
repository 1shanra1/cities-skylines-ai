"""Host-only structured telemetry recorder for Cities: Skylines eval runs.

Writes strictly to runs/<run_id>/ on the host — never mounted into or visible
from the agent container.
"""

from __future__ import annotations

import json
import re
import threading
import time
from collections import Counter
from datetime import datetime
from pathlib import Path

from cinema import CinemaError, send_mod
from csai import DEFAULT_MOD_HOST, DEFAULT_MOD_PORT, FIELD_SEPARATOR

ALL_HISTORY_METRICS = ",".join([
    "treasury",
    "budget",
    "value",
    "taxation",
    "population",
    "moving",
    "birth",
    "death",
    "employment",
    "jobs",
    "education",
    "students",
    "tourist",
    "tourist_income",
    "happiness",
    "residential",
    "commercial",
    "industry",
    "office",
    "imported_goods",
    "exported_goods",
    "prisoners",
])

VALID_CSAI_COMMANDS = {
    "stats", "map", "look", "advance_time", "problems", "demand", "economy",
    "set_tax", "set_budget", "loan", "info", "electricity", "water", "history",
    "map_tiles", "buy_tile", "network_types", "build_network", "upgrade_network",
    "reverse_road", "find", "zone_types", "zones", "zone", "building_types",
    "buildings", "place_building", "bulldoze", "inspect", "set_junction",
    "priority_road", "switch_building", "empty_building", "relocate_building",
    "allow_intercity_trains", "transit_lines", "create_transit_line",
    "set_transit_line", "delete_transit_line", "districts", "paint_district",
    "erase_district", "rename_district", "policies", "set_policy",
    "set_specialization", "terrain", "terraform", "tree_types", "plant_trees",
    "remove_trees",
}

GAME_COMMAND_RE = re.compile(r"\bcsai\s+([a-z0-9_-]+)")
LOOK_VIEW_RE = re.compile(r"\bcsai\s+look\b[^\n;&|]*--view\s+(?!plain\b)([a-z0-9_-]+)")
COMMAND_EXIT_RE = re.compile(r"^Command exited with code (\d+)\.", re.MULTILINE)


def parse_game_date(date_str: str | None) -> datetime | None:
    if not date_str:
        return None
    for fmt in ("%Y-%m-%d %H:%M", "%Y-%m-%d"):
        try:
            return datetime.strptime(date_str.strip(), fmt)
        except ValueError:
            continue
    return None


def _parse_iso(ts: str | None) -> datetime | None:
    if not ts:
        return None
    try:
        return datetime.fromisoformat(ts.replace("Z", "+00:00"))
    except ValueError:
        return None


def _opt_int(val) -> int | None:
    if val is None:
        return None
    try:
        return int(val)
    except (TypeError, ValueError):
        return None


def _opt_float(val) -> float | None:
    if val is None:
        return None
    try:
        return float(val)
    except (TypeError, ValueError):
        return None


def read_telemetry_rows(run_logs: Path) -> list[dict]:
    path = run_logs / "telemetry.jsonl"
    if not path.is_file():
        return []
    rows: list[dict] = []
    with path.open() as handle:
        for line in handle:
            line = line.strip()
            if not line:
                continue
            try:
                obj = json.loads(line)
            except json.JSONDecodeError:
                continue
            if isinstance(obj, dict):
                rows.append(obj)
    return rows


class TelemetryRecorder:
    """Appends weekly and event-driven city snapshots to runs/<run_id>/telemetry.jsonl."""

    def __init__(
        self,
        run_logs: Path,
        *,
        host: str = DEFAULT_MOD_HOST,
        port: int = DEFAULT_MOD_PORT,
        session_index: int = 1,
    ) -> None:
        self.run_logs = run_logs.resolve()
        self.jsonl_path = self.run_logs / "telemetry.jsonl"
        self.history_path = self.run_logs / "history.json"
        self.host = host
        self.port = port
        self.session_index = session_index
        self._lock = threading.Lock()
        self._mono_start = time.monotonic()
        self._base_wall_seconds = 0.0
        self._sample_index = 0
        self._last_game_frame: int | None = None
        self.last_sample: dict | None = None
        self._load_existing_state()

    def _load_existing_state(self) -> None:
        existing = read_telemetry_rows(self.run_logs)
        if existing:
            self._sample_index = len(existing)
            last = existing[-1]
            self.last_sample = last
            self._base_wall_seconds = float(last.get("wall_seconds") or 0.0)
            if last.get("game_frame") is not None:
                self._last_game_frame = int(last["game_frame"])
        # If prior sessions ran after the last telemetry sample (e.g., crash or long building turn),
        # advance _base_wall_seconds to the cumulative active session duration from run.json.
        run_json = self.run_logs / "run.json"
        if run_json.is_file():
            try:
                details = json.loads(run_json.read_text())
                prior_dur = _sessions_active_duration(details.get("sessions") or [])
                if prior_dur is not None and prior_dur > self._base_wall_seconds:
                    self._base_wall_seconds = prior_dur
            except (OSError, json.JSONDecodeError):
                pass

    def set_session_index(self, session_index: int) -> None:
        with self._lock:
            self.session_index = session_index

    def _elapsed_wall_seconds(self) -> float:
        return round(self._base_wall_seconds + (time.monotonic() - self._mono_start), 2)

    def _append_samples(self, raw_samples: list[dict]) -> list[dict]:
        if not raw_samples:
            return []
        self.run_logs.mkdir(parents=True, exist_ok=True)
        now_iso = datetime.now().astimezone().isoformat(timespec="seconds")
        wall_sec = self._elapsed_wall_seconds()
        written: list[dict] = []
        with self.jsonl_path.open("a") as handle:
            for raw in raw_samples:
                if not isinstance(raw, dict):
                    continue
                frame = raw.get("game_frame")
                trigger = raw.get("trigger") or ""
                if (
                    frame is not None
                    and self._last_game_frame is not None
                    and int(frame) == self._last_game_frame
                    and trigger not in ("start", "end")
                ):
                    continue
                row = {
                    "sample_index": self._sample_index,
                    "wall_time": now_iso,
                    "wall_seconds": wall_sec,
                    "session_index": self.session_index,
                }
                for k, v in raw.items():
                    if k != "ok":
                        row[k] = v
                handle.write(json.dumps(row, separators=(",", ":")) + "\n")
                self._sample_index += 1
                if frame is not None:
                    self._last_game_frame = int(frame)
                self.last_sample = row
                written.append(row)
            handle.flush()
        return written

    def capture_snapshot(self, trigger: str = "manual") -> dict | None:
        with self._lock:
            try:
                ans = send_mod("telemetry", trigger, host=self.host, port=self.port, timeout=20.0)
            except CinemaError:
                return None
            written = self._append_samples([ans])
            return written[-1] if written else self.last_sample

    def drain_after_advance(self) -> list[dict]:
        with self._lock:
            try:
                ans = send_mod("telemetry_drain", host=self.host, port=self.port, timeout=20.0)
            except CinemaError:
                return []
            samples = ans.get("samples") or []
            return self._append_samples(samples)

    def dump_native_history(self) -> Path | None:
        try:
            ans = send_mod("history", ALL_HISTORY_METRICS, 256, host=self.host, port=self.port, timeout=30.0)
        except CinemaError:
            return None

        metrics_meta = []
        for raw_row in ans.get("metrics") or []:
            parts = raw_row.split(FIELD_SEPARATOR)
            if len(parts) >= 9:
                metrics_meta.append({
                    "slug": parts[0],
                    "name": parts[1],
                    "category": parts[2],
                    "unit": parts[3],
                    "samples": int(parts[4]) if parts[4].isdigit() else 0,
                    "first": _opt_float(parts[5]),
                    "min": _opt_float(parts[6]),
                    "max": _opt_float(parts[7]),
                    "last": _opt_float(parts[8]),
                })

        slugs = [m["slug"] for m in metrics_meta]
        series_rows = []
        for raw_row in ans.get("rows") or []:
            parts = raw_row.split(FIELD_SEPARATOR)
            if not parts:
                continue
            entry: dict[str, str | float | None] = {"date": parts[0]}
            for idx, slug in enumerate(slugs):
                entry[slug] = _opt_float(parts[idx + 1]) if idx + 1 < len(parts) else None
            series_rows.append(entry)

        payload = {
            "captured_at": datetime.now().astimezone().isoformat(timespec="seconds"),
            "sample_count": int(ans.get("sample_count") or 0),
            "points_returned": int(ans.get("points_returned") or 0),
            "start_date": ans.get("start_date") or "",
            "end_date": ans.get("end_date") or "",
            "metrics": metrics_meta,
            "rows": series_rows,
        }
        self.run_logs.mkdir(parents=True, exist_ok=True)
        tmp = self.history_path.with_suffix(".tmp.json")
        tmp.write_text(json.dumps(payload, indent=2))
        tmp.replace(self.history_path)
        return self.history_path


def _sessions_active_duration(sessions: list[dict]) -> float | None:
    total = 0.0
    counted = 0
    for s in sessions:
        t0 = _parse_iso(s.get("started"))
        t1 = _parse_iso(s.get("ended"))
        if t0 is not None and t1 is not None and t1 >= t0:
            total += (t1 - t0).total_seconds()
            counted += 1
    return round(total, 1) if counted > 0 else None


def _count_commands_in_cmdline(cmdline: str, cmd_counts: Counter[str]) -> tuple[int, int]:
    """Count valid csai subcommands, --preview flags, and --view info overlays."""
    for sub in GAME_COMMAND_RE.findall(cmdline):
        if sub in VALID_CSAI_COMMANDS:
            cmd_counts[sub] += 1
    previews = cmdline.count("--preview")
    look_views = len(LOOK_VIEW_RE.findall(cmdline))
    return previews, look_views


def _analyze_transcript(run_logs: Path, agent_name: str, sessions_meta: list[dict]) -> dict:
    transcript = run_logs / "transcript.jsonl"
    stats: dict = {
        "total_tool_calls": 0,
        "failed_tool_calls": 0,
        "tool_error_rate": 0.0,
        "csai_commands_total": 0,
        "csai_command_counts": {},
        "look_calls": 0,
        "preview_calls": 0,
        "advance_time_calls": 0,
        "bulldoze_calls": 0,
        "info_view_calls": 0,
        "input_tokens": None,
        "output_tokens": None,
        "cache_read_tokens": None,
        "cache_creation_tokens": None,
        "thinking_tokens": None,
        "total_cost_usd": None,
        "duration_seconds": _sessions_active_duration(sessions_meta),
    }
    if not transcript.is_file():
        return stats

    cmd_counts: Counter[str] = Counter()
    total_tools = 0
    failed_tools = 0
    preview_calls = 0
    look_view_calls = 0

    if agent_name == "agy":
        agy_tools: dict[tuple[int, int], tuple[str, dict, bool]] = {}
        agy_session = 1
        # Antigravity reports cumulative usage per conversation_id across resumed sessions;
        # keep the latest/max totals per conversation_id and sum across distinct conversation_ids.
        conv_usage: dict[str, dict[str, int]] = {}
        fallback_dur = 0.0
        has_fallback_dur = False

        with transcript.open() as handle:
            for line in handle:
                try:
                    ev = json.loads(line)
                except json.JSONDecodeError:
                    continue
                if not isinstance(ev, dict):
                    continue
                if ev.get("csai_event") == "session_resumed":
                    agy_session = int(ev.get("session") or (agy_session + 1))
                    continue
                kind = ev.get("event")
                if kind == "step_update":
                    upd = ev.get("step_update") or {}
                    idx = upd.get("step_index")
                    if upd.get("step_type") == "tool" and idx is not None:
                        tname = upd.get("tool_name") or ""
                        info = upd.get("tool_info") or {}
                        params = info.get("parameters") or {}
                        out = info.get("output") or ""
                        err = info.get("error")
                        exit_m = COMMAND_EXIT_RE.search(out) if tname == "run_command" else None
                        failed = bool(err) or (exit_m is not None and int(exit_m.group(1)) != 0)
                        agy_tools[(agy_session, int(idx))] = (tname, params, failed)
                elif kind == "result":
                    res = ev.get("result") or {}
                    conv_id = str(res.get("conversation_id") or f"session-{agy_session}")
                    if res.get("duration_seconds") is not None and conv_id not in conv_usage:
                        fallback_dur += float(res["duration_seconds"])
                        has_fallback_dur = True
                    usage = res.get("usage") or {}
                    if isinstance(usage, dict) and any(k in usage for k in ("input_tokens", "output_tokens")):
                        prev = conv_usage.get(conv_id) or {}
                        conv_usage[conv_id] = {
                            "input": max(prev.get("input", 0), int(usage.get("input_tokens") or 0)),
                            "output": max(prev.get("output", 0), int(usage.get("output_tokens") or 0)),
                            "cache_read": max(
                                prev.get("cache_read", 0),
                                int(
                                    usage.get("cache_read_tokens")
                                    or usage.get("cache_read_input_tokens")
                                    or usage.get("cached_tokens")
                                    or 0
                                ),
                            ),
                            "thinking": max(prev.get("thinking", 0), int(usage.get("thinking_tokens") or 0)),
                        }

        for tname, params, failed in agy_tools.values():
            total_tools += 1
            if failed:
                failed_tools += 1
            if tname == "run_command":
                p, lv = _count_commands_in_cmdline(params.get("CommandLine") or "", cmd_counts)
                preview_calls += p
                look_view_calls += lv

        if conv_usage:
            stats["input_tokens"] = sum(u["input"] for u in conv_usage.values())
            stats["output_tokens"] = sum(u["output"] for u in conv_usage.values())
            stats["cache_read_tokens"] = sum(u["cache_read"] for u in conv_usage.values())
            stats["thinking_tokens"] = sum(u["thinking"] for u in conv_usage.values())
        if stats["duration_seconds"] is None and has_fallback_dur:
            stats["duration_seconds"] = round(fallback_dur, 1)
    else:
        # Claude Code: track per-session result usage AND deduplicated assistant message.usage
        # so timed-out sessions (which never emit a `result` event) still account for 100% of tokens!
        sessions_data: list[dict] = []

        def new_session_bucket() -> dict:
            return {
                "has_result": False,
                "result_usage": None,
                "result_cost": None,
                "result_dur": None,
                "assistant_msgs": {},  # message.id -> usage dict
                "first_ts": None,
                "last_ts": None,
            }

        cur = new_session_bucket()
        sessions_data.append(cur)

        with transcript.open() as handle:
            for line in handle:
                try:
                    ev = json.loads(line)
                except json.JSONDecodeError:
                    continue
                if not isinstance(ev, dict):
                    continue
                if ev.get("csai_event") == "session_resumed":
                    cur = new_session_bucket()
                    sessions_data.append(cur)
                    continue

                ts = _parse_iso(ev.get("timestamp"))
                if ts is not None:
                    if cur["first_ts"] is None:
                        cur["first_ts"] = ts
                    cur["last_ts"] = ts

                ev_type = ev.get("type")
                if ev_type == "result":
                    cur["has_result"] = True
                    if ev.get("duration_ms") is not None:
                        cur["result_dur"] = float(ev["duration_ms"]) / 1000.0
                    if ev.get("total_cost_usd") is not None:
                        cur["result_cost"] = float(ev["total_cost_usd"])
                    if isinstance(ev.get("usage"), dict):
                        cur["result_usage"] = ev["usage"]
                elif ev_type == "assistant":
                    msg = ev.get("message")
                    if isinstance(msg, dict):
                        mid = msg.get("id")
                        usage = msg.get("usage")
                        if mid and isinstance(usage, dict):
                            cur["assistant_msgs"][mid] = usage

                msg = ev.get("message")
                content = msg.get("content") if isinstance(msg, dict) else None
                if isinstance(content, list):
                    for block in content:
                        if not isinstance(block, dict):
                            continue
                        btype = block.get("type")
                        if btype == "tool_use":
                            total_tools += 1
                            if block.get("name") == "Bash":
                                cmdline = (block.get("input") or {}).get("command") or ""
                                p, lv = _count_commands_in_cmdline(cmdline, cmd_counts)
                                preview_calls += p
                                look_view_calls += lv
                        elif btype == "tool_result" and block.get("is_error"):
                            failed_tools += 1

        in_tok = out_tok = cache_read = cache_create = thinking = 0
        has_tokens = False
        has_thinking = False
        total_cost = 0.0
        has_cost = False
        cost_complete = True
        fallback_dur = 0.0
        has_fallback_dur = False

        for sb in sessions_data:
            if sb["has_result"] and isinstance(sb["result_usage"], dict):
                u = sb["result_usage"]
                in_tok += int(u.get("input_tokens") or 0)
                out_tok += int(u.get("output_tokens") or 0)
                cache_read += int(u.get("cache_read_input_tokens") or 0)
                cache_create += int(u.get("cache_creation_input_tokens") or 0)
                t_det = (u.get("output_tokens_details") or {}).get("thinking_tokens")
                if t_det is not None:
                    thinking += int(t_det)
                    has_thinking = True
                has_tokens = True
            elif sb["assistant_msgs"]:
                cost_complete = False
                for u in sb["assistant_msgs"].values():
                    in_tok += int(u.get("input_tokens") or 0)
                    out_tok += int(u.get("output_tokens") or 0)
                    cache_read += int(u.get("cache_read_input_tokens") or 0)
                    cache_create += int(u.get("cache_creation_input_tokens") or 0)
                    t_det = (u.get("output_tokens_details") or {}).get("thinking_tokens")
                    if t_det is not None:
                        thinking += int(t_det)
                        has_thinking = True
                    has_tokens = True

            if sb["result_cost"] is not None:
                total_cost += sb["result_cost"]
                has_cost = True
            if sb["result_dur"] is not None:
                fallback_dur += sb["result_dur"]
                has_fallback_dur = True
            elif sb["first_ts"] is not None and sb["last_ts"] is not None and sb["last_ts"] >= sb["first_ts"]:
                fallback_dur += (sb["last_ts"] - sb["first_ts"]).total_seconds()
                has_fallback_dur = True

        if has_tokens:
            stats["input_tokens"] = in_tok
            stats["output_tokens"] = out_tok
            stats["cache_read_tokens"] = cache_read
            stats["cache_creation_tokens"] = cache_create
        if has_thinking:
            stats["thinking_tokens"] = thinking
        if has_cost and cost_complete:
            stats["total_cost_usd"] = round(total_cost, 4)
        if stats["duration_seconds"] is None and has_fallback_dur:
            stats["duration_seconds"] = round(fallback_dur, 1)

    stats["total_tool_calls"] = total_tools
    stats["failed_tool_calls"] = failed_tools
    stats["tool_error_rate"] = round(failed_tools / total_tools, 4) if total_tools > 0 else 0.0
    stats["csai_commands_total"] = sum(cmd_counts.values())
    stats["csai_command_counts"] = dict(cmd_counts.most_common())
    stats["look_calls"] = cmd_counts.get("look", 0) + cmd_counts.get("map", 0)
    stats["preview_calls"] = preview_calls
    stats["advance_time_calls"] = cmd_counts.get("advance_time", 0)
    stats["bulldoze_calls"] = cmd_counts.get("bulldoze", 0)
    stats["info_view_calls"] = (
        cmd_counts.get("info", 0)
        + cmd_counts.get("electricity", 0)
        + cmd_counts.get("water", 0)
        + look_view_calls
    )
    return stats


def _count_notes(run_logs: Path) -> tuple[int, int]:
    for candidate in (Path("/private/tmp/agent-runs") / run_logs.name / "workspace" / "notes", run_logs / "workspace" / "notes"):
        if candidate.is_dir():
            files = [
                p for p in candidate.rglob("*")
                if p.is_file() and not any(part.startswith(".") for part in p.relative_to(candidate).parts)
            ]
            return len(files), sum(p.stat().st_size for p in files)
    return 0, 0


def _dedup_by_frame(rows: list[dict]) -> list[dict]:
    """Keep the latest sample per distinct game_frame, sorted chronologically."""
    by_frame: dict[int, dict] = {}
    fallback: list[dict] = []
    for r in rows:
        f = _opt_int(r.get("game_frame"))
        if f is None:
            fallback.append(r)
        else:
            by_frame[f] = r
    return [by_frame[k] for k in sorted(by_frame)] + fallback


def _time_weighted_avg(rows: list[dict], key: str) -> float | None:
    """Compute game-frame-weighted average across frame-sorted samples (fallback to simple mean)."""
    pts: list[tuple[int | None, float]] = []
    for r in rows:
        v = _opt_float(r.get(key))
        if v is not None:
            pts.append((_opt_int(r.get("game_frame")), v))
    if not pts:
        return None
    if len(pts) == 1:
        return round(pts[0][1], 2)

    weighted_sum = 0.0
    total_dt = 0.0
    for i in range(1, len(pts)):
        f0, v0 = pts[i - 1]
        f1, v1 = pts[i]
        if f0 is not None and f1 is not None and f1 > f0:
            dt = float(f1 - f0)
            weighted_sum += 0.5 * (v0 + v1) * dt
            total_dt += dt
    if total_dt > 0.0:
        return round(weighted_sum / total_dt, 2)
    return round(sum(v for _, v in pts) / len(pts), 2)


def _extract_milestones_timeline(rows: list[dict]) -> list[dict]:
    timeline: list[dict] = []
    highest = 0
    for r in rows:
        passed = _opt_int(r.get("milestones_passed")) or 0
        if passed > highest:
            timeline.append({
                "milestone_index": passed,
                "milestone_name": r.get("latest_milestone") or f"Milestone {passed}",
                "game_frame": _opt_int(r.get("game_frame")),
                "game_date": r.get("game_date") or "",
                "wall_seconds": _opt_float(r.get("wall_seconds")),
            })
            highest = passed
    return timeline


def build_run_summary(run_logs: Path) -> dict | None:
    run_json_path = run_logs / "run.json"
    if not run_json_path.is_file():
        return None
    details = json.loads(run_json_path.read_text())
    agent_name = details.get("agent") or "claude-code"
    task_text = details.get("task") or ""
    goal = task_text.split("\n---\n")[-1].strip()
    first_line = goal.split("\n")[0].split(". ")[0].rstrip(".")
    title = re.sub(r"^#+\s*", "", first_line).replace("`", "").replace("**", "").strip()

    rows = read_telemetry_rows(run_logs)
    sessions = details.get("sessions") or []
    proc = _analyze_transcript(run_logs, agent_name, sessions)
    notes_count, notes_bytes = _count_notes(run_logs)

    is_bailout = details.get("ended") == "bailout"
    ended_at = sessions[-1].get("ended") if sessions and sessions[-1].get("ended") else ""
    if is_bailout:
        end_reason = "bailout"
    elif sessions and sessions[-1].get("exit_code") is not None:
        end_reason = "completed" if int(sessions[-1]["exit_code"]) == 0 else "error"
    else:
        end_reason = "running"

    summary: dict = {
        "run_id": run_logs.name,
        "agent": agent_name,
        "model": details.get("model") or "",
        "effort": details.get("effort") or "",
        "title": title,
        "started": details.get("started") or "",
        "ended": ended_at,
        "end_reason": end_reason,
        "bailout": is_bailout,
        "sessions_count": max(1, len(sessions)),
        "duration_minutes_budget": _opt_float(details.get("duration_minutes")),
        "duration_seconds": proc["duration_seconds"],
        "host_overhead_seconds": _opt_float(details.get("host_overhead_seconds")),
        "task_file": details.get("task_file") or "",
        "task_hash": details.get("task_hash") or "",
        "git_commit": details.get("git_commit") or "",
        "telemetry_samples_count": len(rows),
        "notes_files_count": notes_count,
        "notes_total_bytes": notes_bytes,
        "has_evolution_video": (run_logs / "evolution.mp4").is_file(),
        "has_traffic_video": (run_logs / "traffic-evolution.mp4").is_file(),
        "has_walkthrough_video": (run_logs / "walkthrough.mp4").is_file(),
        "has_snapshots": (run_logs / "snapshots").is_dir() and any((run_logs / "snapshots").glob("*.jpg")),
        **{k: v for k, v in proc.items() if k != "duration_seconds"},
    }

    if rows:
        ordered = _dedup_by_frame(rows)
        first = ordered[0]
        last = ordered[-1]
        d0 = parse_game_date(first.get("game_date"))
        d1 = parse_game_date(last.get("game_date"))
        game_days = round((d1 - d0).total_seconds() / 86400.0, 1) if (d0 and d1) else 0.0

        def max_field(key: str) -> float | None:
            vals = [v for r in ordered if (v := _opt_float(r.get(key))) is not None]
            return max(vals) if vals else None

        def min_field(key: str) -> float | None:
            vals = [v for r in ordered if (v := _opt_float(r.get(key))) is not None]
            return min(vals) if vals else None

        pop_rows = [r for r in ordered if (_opt_int(r.get("population")) or 0) > 0] or ordered
        traffic_vals = [v for r in pop_rows if (v := _opt_int(r.get("traffic_flow_pct"))) is not None]

        # Service adequacy rollups
        lf_cap = _opt_int(last.get("landfill_capacity")) or 0
        lf_stored = _opt_int(last.get("landfill_stored")) or 0
        landfill_fill_pct = round(100.0 * lf_stored / lf_cap, 1) if lf_cap > 0 else None

        garb_prod = _opt_int(last.get("garbage_production")) or 0
        incin_cap = _opt_int(last.get("incineration_capacity")) or 0
        incineration_ratio = round(incin_cap / garb_prod, 2) if garb_prod > 0 else None

        drink_water_pol = last.get("drinking_water_pollution_pct")
        if drink_water_pol is None:
            drink_water_pol = last.get("water_pollution_pct")

        summary.update({
            "map_name": last.get("map_name") or first.get("map_name") or "",
            "environment": last.get("environment") or first.get("environment") or "",
            "start_game_date": first.get("game_date") or "",
            "final_game_date": last.get("game_date") or "",
            "final_game_frame": _opt_int(last.get("game_frame")),
            "game_days_simulated": game_days,
            "final_population": _opt_int(last.get("population")),
            "peak_population": _opt_int(max_field("population")),
            "final_money_cents": _opt_int(last.get("money_cents")),
            "min_money_cents": _opt_int(min_field("money_cents")),
            "final_cash_delta_cents": _opt_int(last.get("cash_delta_cents")),
            "final_income_total_cents": _opt_int(last.get("income_total_cents")),
            "final_expense_total_cents": _opt_int(last.get("expense_total_cents")),
            "final_loan_debt_cents": _opt_int(last.get("loan_debt_cents")),
            "final_land_value_avg": _opt_int(last.get("land_value_avg")),
            "final_city_asset_value_cents": _opt_int(last.get("city_asset_value_cents")),
            "final_city_value_cents": _opt_int(last.get("city_value_cents")),
            "final_milestones_passed": _opt_int(last.get("milestones_passed")),
            "final_latest_milestone": last.get("latest_milestone") or "",
            "milestones_timeline": _extract_milestones_timeline(ordered),
            "final_owned_tiles": _opt_int(last.get("owned_tiles")),
            "final_traffic_flow_pct": _opt_int(last.get("traffic_flow_pct")),
            "avg_traffic_flow_pct": _time_weighted_avg(pop_rows, "traffic_flow_pct"),
            "min_traffic_flow_pct": min(traffic_vals) if traffic_vals else None,
            "final_road_congested_segments": _opt_int(last.get("road_congested_segments")),
            "final_road_length_m": _opt_float(last.get("road_length_m")),
            "final_transit_riders_total": _opt_int(last.get("transit_riders_total")),
            "final_transit_lines_total": _opt_int(last.get("transit_lines_total")),
            "final_happiness_overall": _opt_int(last.get("happiness_overall")),
            "avg_happiness_overall": _time_weighted_avg(pop_rows, "happiness_overall"),
            "final_health_avg": _opt_int(last.get("health_avg")),
            "final_unemployment_pct": _opt_int(last.get("unemployment_pct")),
            "final_crime_rate": _opt_int(last.get("crime_rate")),
            "final_fire_hazard": _opt_int(last.get("fire_hazard")),
            "final_ground_pollution_pct": _opt_int(last.get("ground_pollution_pct")),
            "final_drinking_water_pollution_pct": _opt_int(drink_water_pol),
            "final_noise_pollution_pct": _opt_int(last.get("noise_pollution_pct")),
            "final_sewage_treatment_pct": _opt_int(last.get("sewage_treatment_pct")),
            "final_res_buildings_ground_polluted": _opt_int(last.get("res_buildings_ground_polluted")),
            "final_res_buildings_noise_polluted": _opt_int(last.get("res_buildings_noise_polluted")),
            "final_electricity_capacity_mw": _opt_int(last.get("electricity_capacity_mw")),
            "final_electricity_consumption_mw": _opt_int(last.get("electricity_consumption_mw")),
            "final_electricity_renewable_mw": _opt_int(last.get("electricity_renewable_mw")),
            "final_electricity_clean_mw": _opt_int(last.get("electricity_clean_mw")),
            "final_landfill_fill_pct": landfill_fill_pct,
            "final_incineration_ratio": incineration_ratio,
            "final_edu_elem_rate": _opt_int(last.get("edu_elem_rate")),
            "final_edu_high_rate": _opt_int(last.get("edu_high_rate")),
            "final_edu_uni_rate": _opt_int(last.get("edu_uni_rate")),
            "final_avg_level_res": _opt_float(last.get("avg_level_res")),
            "final_avg_level_com": _opt_float(last.get("avg_level_com")),
            "final_avg_level_ind": _opt_float(last.get("avg_level_ind")),
            "final_avg_level_off": _opt_float(last.get("avg_level_off")),
            "final_buildings_zoned_total": _opt_int(last.get("buildings_zoned_total")),
            "final_buildings_res_high": _opt_int(last.get("buildings_res_high")),
            "final_buildings_com_high": _opt_int(last.get("buildings_com_high")),
            "final_buildings_abandoned": _opt_int(last.get("buildings_abandoned")),
            "final_buildings_parks": _opt_int(last.get("buildings_parks")),
            "final_districts_count": _opt_int(last.get("districts_count")),
            "final_specialized_districts_count": _opt_int(last.get("specialized_districts_count")),
            "final_problems_total": _opt_int(last.get("problems_total")),
            "max_problems_total": _opt_int(max_field("problems_total")),
            "avg_demand_res": _time_weighted_avg(ordered, "demand_res"),
            "avg_demand_com": _time_weighted_avg(ordered, "demand_com"),
            "avg_demand_ind": _time_weighted_avg(ordered, "demand_ind"),
        })

    out_path = run_logs / "summary.json"
    tmp = out_path.with_suffix(".tmp.json")
    tmp.write_text(json.dumps(summary, indent=2))
    tmp.replace(out_path)
    return summary
