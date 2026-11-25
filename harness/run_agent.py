import argparse
import hashlib
import json
import os
import re
import shlex
import shutil
import subprocess
import sys
import threading
import time
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

from agents import AGENTS, AgentCli, AgentRun
from cinema import (
    CinemaError,
    EvolutionRecorder,
    build_evolution_video,
    build_mosaic_evolution_video,
    build_tile_evolution_videos,
    build_traffic_evolution_video,
    capture_report_card_plates,
    capture_tile_mosaic,
    record_tile_walkthrough,
    record_walkthrough,
)
from csai import BAILOUT_FILE, MOD_HOST_VARIABLE, MOD_PORT_VARIABLE
from export_metrics import upsert_run
from problems import STATE_FOLDER_VARIABLE
from saves import SaveError, default_run_save_name, load_save_and_wait, save_city
from telemetry import TelemetryRecorder
from sandbox import (
    CONTAINER_CSAI_DIR,
    GameBridge,
    Mount,
    container_command,
    kill_container,
    missing_sandbox,
    stage_csai_client,
    stop_container,
)

REPOSITORY = Path(__file__).resolve().parent.parent
PROMPTS = REPOSITORY / "harness" / "prompts"
RUNS = REPOSITORY / "runs"
LIVE_RUNS = Path("/private/tmp/agent-runs")
GAME_CLI = REPOSITORY / "harness" / "csai.py"
START_MAP = "start-map.png"
NOTES_DIR_NAME = "notes"
BRIEFING_AT_DRY_RUN = "(the start-of-run briefing is read from the game when the run starts)"
DEFAULT_RESUME_MESSAGE = (
    "Session resumed after a pause. Check your notes/ folder and current city state, "
    "then continue working toward your goal."
)
WRAP_UP_GRACE_SECONDS = 300
WRAP_UP_MESSAGE = (
    "The run is now wrapping up (time limit reached). Please finish any small remaining work, "
    "update your notes/ with a final status summary and reflection (including anything about the tools "
    "that was confusing or got in your way), then write a concise final report and end your turn."
)


class GameNotReady(Exception):
    pass


@dataclass(frozen=True)
class RunFolders:
    run_id: str
    logs: Path
    live: Path

    @property
    def workspace(self) -> Path:
        return self.live / "workspace"

    @property
    def notes(self) -> Path:
        return self.workspace / NOTES_DIR_NAME

    @property
    def game_state(self) -> Path:
        return self.live / "game-state"

    @property
    def csai_client(self) -> Path:
        return self.live / "csai"

    def keep_workspace(self) -> None:
        archived_workspace = self.logs / "workspace"
        if archived_workspace.exists():
            shutil.rmtree(archived_workspace)
        if self.workspace.exists():
            shutil.move(self.workspace, archived_workspace)
        archived_state = self.logs / "game-state"
        if archived_state.exists():
            shutil.rmtree(archived_state)
        if self.game_state.exists():
            shutil.move(self.game_state, archived_state)
        if self.live.exists():
            shutil.rmtree(self.live)

    def discard(self) -> None:
        if self.logs.exists():
            shutil.rmtree(self.logs)
        if self.live.exists():
            shutil.rmtree(self.live)


def create_run_folders(agent: AgentCli) -> RunFolders:
    run_id = f"{datetime.now():%Y%m%d-%H%M%S}-{agent.name}"
    folders = RunFolders(run_id=run_id, logs=RUNS / run_id, live=LIVE_RUNS / run_id)
    folders.logs.mkdir(parents=True)
    folders.notes.mkdir(parents=True)
    folders.game_state.mkdir(parents=True)
    stage_csai_client(folders.csai_client)
    return folders


def resolve_run_folder(reference: str) -> Path:
    candidate = Path(reference)
    if candidate.is_dir() and (candidate / "run.json").is_file():
        return candidate.resolve()
    by_id = RUNS / reference
    if by_id.is_dir() and (by_id / "run.json").is_file():
        return by_id.resolve()
    raise GameNotReady(f"run '{reference}' not found (expected a run id or path containing run.json)")


def restore_run_folders(run_logs: Path, *, dry_run: bool = False) -> RunFolders:
    run_id = run_logs.name
    folders = RunFolders(run_id=run_id, logs=run_logs, live=LIVE_RUNS / run_id)
    if dry_run:
        return folders
    if folders.live.exists():
        shutil.rmtree(folders.live)
    folders.live.mkdir(parents=True)
    archived_workspace = run_logs / "workspace"
    if archived_workspace.exists():
        shutil.move(archived_workspace, folders.workspace)
    else:
        folders.workspace.mkdir(parents=True)
    folders.notes.mkdir(parents=True, exist_ok=True)
    archived_state = run_logs / "game-state"
    if archived_state.exists():
        shutil.move(archived_state, folders.game_state)
    else:
        folders.game_state.mkdir(parents=True)
    stage_csai_client(folders.csai_client)
    return folders


def list_notes_files(notes_dir: Path) -> list[str]:
    if not notes_dir.is_dir():
        return []
    return sorted(
        str(path.relative_to(notes_dir))
        for path in notes_dir.rglob("*")
        if path.is_file() and not any(part.startswith(".") for part in path.relative_to(notes_dir).parts)
    )


def briefing(folders: RunFolders) -> str:
    stats = run_game_cli(folders, "stats")
    overview = run_game_cli(folders, "map", "--out", START_MAP)
    return "\n\n".join([
        "START OF GAME. The city is loaded and paused.",
        stats,
        f"The start map is saved as {START_MAP}.\n{overview}",
        f"Your persistent notes folder for this run is `{NOTES_DIR_NAME}/`.",
    ])


def wait_for_game_stats(folders: RunFolders, wait_seconds: float = 180.0) -> str:
    deadline = time.monotonic() + wait_seconds
    last_error: GameNotReady | None = None
    while True:
        try:
            return run_game_cli(folders, "stats")
        except GameNotReady as problem:
            last_error = problem
            msg = str(problem)
            transient = any(
                hint in msg
                for hint in ("didn't answer in time", "closed the connection", "Broken pipe", "Connection reset")
            )
            if time.monotonic() >= deadline or not transient:
                raise last_error
            print("Waiting for an in-flight game command to finish before resuming...", flush=True)
            time.sleep(2.0)


def resume_briefing(folders: RunFolders, details: dict, message: str, *, fresh_context: bool) -> str:
    stats = wait_for_game_stats(folders)
    note_files = list_notes_files(folders.notes)
    if note_files:
        notes_summary = "Files currently in `notes/`: " + ", ".join(note_files)
    else:
        notes_summary = "No files in `notes/` yet."

    header = "SESSION RESUMED (fresh context — read your `notes/` folder to recover your plans)." if fresh_context else "SESSION RESUMED."
    parts = [header, stats, notes_summary]
    if fresh_context:
        original_goal = details.get("task", "").split("\n---\n")[-1].strip()
        if original_goal:
            parts.append(f"Original task:\n{original_goal}")
    parts.append(message)
    return "\n\n".join(parts)


def run_game_cli(folders: RunFolders, *arguments: str) -> str:
    environment = os.environ | {STATE_FOLDER_VARIABLE: str(folders.game_state)}
    result = subprocess.run([sys.executable, str(GAME_CLI), *arguments], cwd=folders.workspace,
                            env=environment, capture_output=True, text=True)
    if result.returncode != 0:
        raise GameNotReady(result.stderr.strip())
    return result.stdout.strip()


def sandbox_command(
    agent: AgentCli,
    run: AgentRun,
    folders: RunFolders,
    bridge_host: str,
    bridge_port: int,
    name: str,
) -> list[str]:
    agent.config_folder.mkdir(parents=True, exist_ok=True)
    mounts = [
        Mount(folders.workspace, folders.workspace),
        Mount(folders.game_state, folders.game_state),
        Mount(folders.csai_client, CONTAINER_CSAI_DIR, readonly=True),
        Mount(agent.config_folder, agent.container_config_path),
    ]
    environment = agent.environment() | {
        MOD_HOST_VARIABLE: bridge_host,
        MOD_PORT_VARIABLE: str(bridge_port),
        STATE_FOLDER_VARIABLE: str(folders.game_state),
    }
    return container_command(
        agent.command(run),
        workdir=folders.workspace,
        mounts=mounts,
        environment=environment,
        name=name,
    )


def load_run_details(run_folder: Path) -> dict:
    return json.loads((run_folder / "run.json").read_text())


def save_run_details(run_folder: Path, details: dict) -> None:
    (run_folder / "run.json").write_text(json.dumps(details, indent=2))


def _short_sha256(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()[:12]


def _git_commit_sha() -> str:
    try:
        res = subprocess.run(
            ["git", "rev-parse", "--short", "HEAD"],
            cwd=REPOSITORY,
            capture_output=True,
            text=True,
            timeout=3,
        )
        return res.stdout.strip() if res.returncode == 0 else ""
    except OSError:
        return ""


def record_initial(
    run_folder: Path,
    agent: AgentCli,
    run: AgentRun,
    command: list[str],
    container_name: str,
    *,
    duration_minutes: float | None = None,
    task_file: str = "",
) -> dict:
    now = datetime.now().isoformat(timespec="seconds")
    details = {
        "agent": agent.name,
        "started": now,
        "max_turns": run.max_turns,
        "duration_minutes": duration_minutes,
        "task_file": task_file,
        "task_hash": _short_sha256(run.task.split("\n---\n")[-1].strip()),
        "system_prompt_hash": _short_sha256(run.system_prompt or ""),
        "git_commit": _git_commit_sha(),
        "host_overhead_seconds": 0.0,
        "model": run.model or agent.model,
        "effort": run.effort,
        "container": container_name,
        "task": run.task,
        "system_prompt": run.system_prompt,
        "command": command,
        "session_id": None,
        "sessions": [
            {
                "index": 1,
                "started": now,
                "container": container_name,
                "command": command,
                "fresh_context": False,
                "resumed_from": None,
                "session_id": None,
            }
        ],
    }
    save_run_details(run_folder, details)
    return details


def record_resume(
    run_folder: Path,
    details: dict,
    command: list[str],
    container_name: str,
    *,
    fresh_context: bool,
    resumed_from: str | None,
    prompt: str,
) -> tuple[dict, int]:
    now = datetime.now().isoformat(timespec="seconds")
    sessions = details.setdefault("sessions", [
        {
            "index": 1,
            "started": details.get("started", now),
            "container": details.get("container"),
            "command": details.get("command"),
            "fresh_context": False,
            "resumed_from": None,
            "session_id": details.get("session_id"),
        }
    ])
    session_index = len(sessions) + 1
    sessions.append({
        "index": session_index,
        "started": now,
        "container": container_name,
        "command": command,
        "fresh_context": fresh_context,
        "resumed_from": resumed_from,
        "session_id": resumed_from,
        "prompt": prompt,
    })
    details["container"] = container_name
    details["command"] = command
    save_run_details(run_folder, details)
    return details, session_index


def update_session_id(run_folder: Path, details: dict, sid: str) -> None:
    if details.get("session_id") == sid and details.get("sessions") and details["sessions"][-1].get("session_id") == sid:
        return
    details["session_id"] = sid
    if details.get("sessions"):
        details["sessions"][-1]["session_id"] = sid
    save_run_details(run_folder, details)


def record_session_end(run_folder: Path, details: dict, exit_code: int) -> None:
    now = datetime.now().isoformat(timespec="seconds")
    if details.get("sessions"):
        details["sessions"][-1]["ended"] = now
        details["sessions"][-1]["exit_code"] = exit_code
    save_run_details(run_folder, details)


QUOTA_EXIT_CODE = 75
QUOTA_ERROR_RE = re.compile(
    r"(hit your limit|rate[ _-]?limit|usage limit|quota|out of (extra )?usage|"
    r"too many requests|\b429\b|resets?\s+\d|capacity exhausted|overloaded|credit balance)",
    re.IGNORECASE,
)


@dataclass(frozen=True)
class ScenarioRules:
    win_pop: int | None = None
    win_traffic: int | None = None
    lose_pop: int | None = None
    max_game_days: float | None = None
    start_game_date: datetime | None = None

    @property
    def active(self) -> bool:
        return any(v is not None for v in (self.win_pop, self.win_traffic, self.lose_pop, self.max_game_days))

    def to_dict(self) -> dict:
        return {
            "win_pop": self.win_pop,
            "win_traffic": self.win_traffic,
            "lose_pop": self.lose_pop,
            "max_game_days": self.max_game_days,
            "start_game_date": self.start_game_date.strftime("%Y-%m-%d %H:%M") if self.start_game_date else None,
        }


def _parse_cs_date(raw: str | None) -> datetime | None:
    if not raw:
        return None
    for fmt in ("%Y-%m-%d %H:%M", "%Y-%m-%d"):
        try:
            return datetime.strptime(raw.strip(), fmt)
        except ValueError:
            continue
    return None


def evaluate_scenario_rules(rules: ScenarioRules | None, sample: dict | None) -> dict | None:
    if rules is None or not rules.active or not sample:
        return None
    pop = sample.get("population")
    flow = sample.get("traffic_flow_pct")
    gdate_str = sample.get("game_date")
    gdate = _parse_cs_date(gdate_str)
    elapsed_days: float | None = None
    if rules.start_game_date is not None and gdate is not None:
        elapsed_days = round((gdate - rules.start_game_date).total_seconds() / 86400.0, 2)

    base = {
        "game_date": gdate_str,
        "game_days_elapsed": elapsed_days,
        "game_weeks_elapsed": round(elapsed_days / 7.0, 1) if elapsed_days is not None else None,
        "population": pop,
        "traffic_flow_pct": flow,
    }
    # Check win first (simultaneous conditions)
    has_win = rules.win_pop is not None or rules.win_traffic is not None
    if has_win:
        pop_ok = True if rules.win_pop is None else (pop is not None and int(pop) > rules.win_pop)
        flow_ok = True if rules.win_traffic is None else (flow is not None and int(flow) > rules.win_traffic)
        if pop_ok and flow_ok:
            return base | {"outcome": "win", "reason": f"Met all win targets (pop={pop}, traffic={flow}%)"}
    # Check lose conditions
    if rules.lose_pop is not None and pop is not None and int(pop) < rules.lose_pop:
        return base | {"outcome": "lose_population", "reason": f"Population fell below {rules.lose_pop:,} ({pop:,})"}
    if rules.max_game_days is not None and elapsed_days is not None and elapsed_days >= rules.max_game_days:
        return base | {"outcome": "lose_time_limit", "reason": f"In-game time limit reached ({elapsed_days:.1f} / {rules.max_game_days:g} days)"}
    return None


@dataclass(frozen=True)
class SessionOutcome:
    exit_code: int
    timed_out: bool
    overhead: float
    quota_reason: str | None = None
    fatal_error: str | None = None
    scenario_result: dict | None = None


def _short_err(text: str, limit: int = 240) -> str:
    single = " ".join(str(text).split())
    return single if len(single) <= limit else single[:limit] + "…"


def detect_quota_error(line: str) -> tuple[str | None, str | None]:
    """Inspect a stream-json line for quota/rate-limit or fatal result errors.

    Returns (quota_reason, fatal_error).
    """
    try:
        event = json.loads(line)
    except json.JSONDecodeError:
        return None, None
    if not isinstance(event, dict):
        return None, None

    # Claude Code explicit rate-limit event
    if event.get("type") == "rate_limit_event":
        info = event.get("rate_limit_info") or {}
        if isinstance(info, dict) and info.get("status") == "rejected":
            resets = info.get("resetsAt")
            suffix = f" (resetsAt={resets})" if resets else ""
            return f"Claude rate limit rejected{suffix}", None

    # Claude Code result event (can exit 0 even when is_error is True!)
    if event.get("type") == "result":
        subtype = str(event.get("subtype") or "")
        is_error = bool(event.get("is_error")) or subtype.startswith("error")
        if is_error:
            parts: list[str] = []
            if isinstance(event.get("result"), str) and event["result"].strip():
                parts.append(event["result"].strip())
            if isinstance(event.get("errors"), list):
                parts.extend(str(e).strip() for e in event["errors"] if e)
            msg = _short_err(" | ".join(parts) or subtype)
            if QUOTA_ERROR_RE.search(msg):
                return msg, None
            return None, msg

    # Antigravity result or error event
    if event.get("event") in ("result", "error"):
        payload = event.get("result") or event.get("error") or {}
        if isinstance(payload, dict):
            status = str(payload.get("status") or "").upper()
            err = payload.get("error")
            err_msg = err.get("message") if isinstance(err, dict) else (str(err) if err else "")
            resp_msg = str(payload.get("response") or payload.get("message") or "")
            combined = _short_err(" | ".join(p for p in (err_msg, resp_msg) if p))
            if status in ("QUOTA_EXCEEDED", "RATE_LIMITED") or (
                (status in ("ERROR", "FAILED") or event.get("event") == "error")
                and combined
                and QUOTA_ERROR_RE.search(combined)
            ):
                return combined or status, None
            if status in ("ERROR", "FAILED") and combined:
                return None, combined

    return None, None


def run_agent(
    agent: AgentCli,
    run: AgentRun,
    folders: RunFolders,
    *,
    resuming: bool = False,
    existing_details: dict | None = None,
    fresh_context: bool = False,
    timeout_seconds: float | None = None,
    evolution: EvolutionRecorder | None = None,
    telemetry: TelemetryRecorder | None = None,
    duration_minutes: float | None = None,
    task_file: str = "",
    scenario_rules: ScenarioRules | None = None,
) -> SessionOutcome:
    session_num = len((existing_details or {}).get("sessions") or [1]) + 1 if resuming else 1
    container_name = f"csai-{folders.run_id}-s{session_num}" if resuming else f"csai-{folders.run_id}"
    if telemetry is not None:
        telemetry.set_session_index(session_num)

    hook_overhead = [0.0]
    hook_lock = threading.Lock()
    scenario_hit: list[dict | None] = [None]

    def on_advance(answer: dict) -> None:
        t_hook = time.monotonic()
        try:
            traffic_pct: int | None = None
            latest = None
            if telemetry is not None:
                drained = telemetry.drain_after_advance()
                latest = drained[-1] if drained else telemetry.last_sample
                if latest and latest.get("traffic_flow_pct") is not None:
                    traffic_pct = int(latest["traffic_flow_pct"])
            if evolution is not None and not answer.get("bailout"):
                evolution.on_advance_time_reply(answer, traffic_flow_pct=traffic_pct)
            if scenario_rules is not None and scenario_rules.active and scenario_hit[0] is None and latest:
                result = evaluate_scenario_rules(scenario_rules, latest)
                if result is not None:
                    scenario_hit[0] = result
                    tag = "SCENARIO VICTORY" if result["outcome"] == "win" else "SCENARIO ENDED"
                    print(f"{tag}: {result['reason']} — stopping {container_name} cleanly...", flush=True)
                    threading.Thread(target=stop_container, args=(container_name,), daemon=True).start()
        finally:
            dt = time.monotonic() - t_hook
            with hook_lock:
                hook_overhead[0] += dt

    hook = on_advance if (telemetry is not None or evolution is not None) else None
    with GameBridge(on_advance_time=hook) as bridge:
        command = sandbox_command(agent, run, folders, bridge.host, bridge.port, container_name)
        if resuming:
            assert existing_details is not None
            details, session_index = record_resume(
                folders.logs,
                existing_details,
                agent.command(run),
                container_name,
                fresh_context=fresh_context,
                resumed_from=run.resume_session_id,
                prompt=run.task,
            )
            transcript_mode = "a"
        else:
            details = record_initial(
                folders.logs,
                agent,
                run,
                agent.command(run),
                container_name,
                duration_minutes=duration_minutes,
                task_file=task_file,
            )
            session_index = 1
            transcript_mode = "w"

        transcript_path = folders.logs / "transcript.jsonl"
        stderr_path = folders.logs / "stderr.log"
        stderr_start_offset = stderr_path.stat().st_size if (resuming and stderr_path.exists()) else 0
        quota_reason: str | None = None
        fatal_error: str | None = None
        with transcript_path.open(transcript_mode) as transcript, stderr_path.open(transcript_mode) as errors:
            if resuming:
                marker = {
                    "csai_event": "session_resumed",
                    "session": session_index,
                    "timestamp": datetime.now().astimezone().isoformat(timespec="seconds"),
                    "fresh_context": fresh_context,
                    "resumed_from": run.resume_session_id,
                    "prompt": run.task,
                }
                transcript.write(json.dumps(marker) + "\n")
                transcript.flush()
            process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=errors, text=True)
            exit_code = 1
            timed_out = threading.Event()
            timer: threading.Timer | None = None
            if timeout_seconds is not None:
                def on_timeout() -> None:
                    timed_out.set()
                    print(f"Time limit reached; stopping {container_name} gracefully...", flush=True)
                    stop_container(container_name)

                timer = threading.Timer(max(1.0, timeout_seconds), on_timeout)
                timer.daemon = True
                timer.start()
            try:
                assert process.stdout is not None
                for number, line in enumerate(process.stdout):
                    transcript.write(line)
                    transcript.flush()
                    if number == 0 and stop_if_exposed(agent, line, process, container_name):
                        exit_code = 1
                        return SessionOutcome(exit_code, False, hook_overhead[0], fatal_error="sandbox exposure detected")
                    q_err, f_err = detect_quota_error(line)
                    if q_err:
                        quota_reason = q_err
                    if f_err:
                        fatal_error = f_err
                    handle_stream_event(agent, line, folders, details, session_index)
                exit_code = process.wait()
                if exit_code != 0 and not timed_out.is_set() and not quota_reason and stderr_path.exists():
                    try:
                        with stderr_path.open("rb") as err_reader:
                            err_reader.seek(stderr_start_offset)
                            new_stderr = err_reader.read().decode("utf-8", errors="replace").strip()
                        if new_stderr and QUOTA_ERROR_RE.search(new_stderr):
                            quota_reason = _short_err(new_stderr.splitlines()[-1])
                        elif new_stderr and not fatal_error:
                            fatal_error = _short_err(new_stderr.splitlines()[-1])
                    except OSError:
                        pass
                return SessionOutcome(
                    exit_code,
                    timed_out.is_set(),
                    hook_overhead[0],
                    quota_reason,
                    fatal_error,
                    scenario_result=scenario_hit[0],
                )
            except KeyboardInterrupt:
                kill_container(container_name)
                process.kill()
                exit_code = 130
                raise
            finally:
                if timer is not None:
                    timer.cancel()
                with hook_lock:
                    added = round(hook_overhead[0], 2)
                details["host_overhead_seconds"] = round(float(details.get("host_overhead_seconds") or 0.0) + added, 2)
                record_session_end(folders.logs, details, exit_code)


def format_minutes(minutes: float) -> str:
    return f"{int(minutes)}" if minutes == int(minutes) else f"{minutes:g}"


def _mark_run_paused(
    run_folder: Path,
    details: dict,
    *,
    reason: str,
    message: str,
    remaining_seconds: float | None,
) -> None:
    details["paused_reason"] = reason
    details["paused_message"] = message
    if remaining_seconds is not None:
        details["remaining_seconds"] = max(0, round(remaining_seconds))
    details["completed"] = False
    save_run_details(run_folder, details)


def _mark_run_completed(run_folder: Path, details: dict) -> None:
    details["paused_reason"] = None
    details["paused_message"] = None
    details["remaining_seconds"] = 0
    details["completed"] = True
    save_run_details(run_folder, details)


def run_with_optional_duration(
    agent: AgentCli,
    initial_run: AgentRun,
    folders: RunFolders,
    *,
    duration_minutes: float | None,
    resuming: bool = False,
    existing_details: dict | None = None,
    fresh_context: bool = False,
    evolution: EvolutionRecorder | None = None,
    telemetry: TelemetryRecorder | None = None,
    task_file: str = "",
    scenario_rules: ScenarioRules | None = None,
) -> tuple[int, bool]:
    """Run the agent (optionally with a timed budget). Returns (exit_code, paused_early)."""
    if duration_minutes is None:
        outcome = run_agent(
            agent,
            initial_run,
            folders,
            resuming=resuming,
            existing_details=existing_details,
            fresh_context=fresh_context,
            evolution=evolution,
            telemetry=telemetry,
            duration_minutes=None,
            task_file=task_file,
            scenario_rules=scenario_rules,
        )
        details = load_run_details(folders.logs)
        if outcome.scenario_result is not None:
            details["scenario_result"] = outcome.scenario_result
            _mark_run_completed(folders.logs, details)
            return 0, False
        if outcome.quota_reason:
            _mark_run_paused(
                folders.logs,
                details,
                reason="quota",
                message=outcome.quota_reason,
                remaining_seconds=None,
            )
            print(
                f"Quota/rate limit reached ({outcome.quota_reason}); paused cleanly "
                f"(resume later with --resume {folders.run_id}).",
                file=sys.stderr,
                flush=True,
            )
            return QUOTA_EXIT_CODE, True
        _mark_run_completed(folders.logs, details)
        return outcome.exit_code, False

    deadline = time.monotonic() + duration_minutes * 60.0
    dur_label = format_minutes(duration_minutes)
    current_run = initial_run
    is_resume = resuming
    details = existing_details
    use_fresh = fresh_context
    quick_exits = 0
    scenario_result: dict | None = None

    while True:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            break
        t0 = time.monotonic()
        outcome = run_agent(
            agent,
            current_run,
            folders,
            resuming=is_resume,
            existing_details=details,
            fresh_context=use_fresh,
            timeout_seconds=remaining,
            evolution=evolution,
            telemetry=telemetry,
            duration_minutes=duration_minutes,
            task_file=task_file,
            scenario_rules=scenario_rules,
        )
        # Credit back any host cinema/telemetry hook time so timed budgets remain fair vs --no-cinema
        deadline += outcome.overhead
        elapsed_turn = time.monotonic() - t0
        details = load_run_details(folders.logs)
        if outcome.scenario_result is not None:
            scenario_result = outcome.scenario_result
            details["scenario_result"] = scenario_result
            save_run_details(folders.logs, details)
            break
        if (folders.game_state / BAILOUT_FILE).exists():
            _mark_run_completed(folders.logs, details)
            return outcome.exit_code, False
        remaining_after = deadline - time.monotonic()
        if outcome.timed_out or remaining_after <= 30.0:
            break
        if outcome.quota_reason or outcome.exit_code != 0:
            reason = "quota" if outcome.quota_reason else f"exit_{outcome.exit_code}"
            msg = outcome.quota_reason or outcome.fatal_error or f"Session exited with code {outcome.exit_code}"
            _mark_run_paused(
                folders.logs,
                details,
                reason=reason,
                message=msg,
                remaining_seconds=remaining_after,
            )
            mins_left = remaining_after / 60.0
            print(
                f"Paused cleanly before the {dur_label}-minute timer finished ({reason}: {msg}).\n"
                f"  ~{mins_left:.1f} min remaining saved in run.json — resume later with:\n"
                f"  .venv/bin/python harness/run_agent.py --resume {folders.run_id}",
                file=sys.stderr,
                flush=True,
            )
            return (QUOTA_EXIT_CODE if outcome.quota_reason else outcome.exit_code), True

        quick_exits = quick_exits + 1 if elapsed_turn < 5.0 else 0
        if quick_exits >= 3:
            _mark_run_paused(
                folders.logs,
                details,
                reason="quick_exits",
                message="Agent exited immediately 3 times in a row",
                remaining_seconds=remaining_after,
            )
            print(
                f"Agent exited immediately 3 times in a row; pausing cleanly "
                f"(~{remaining_after / 60.0:.1f} min left, resume with --resume {folders.run_id}).",
                file=sys.stderr,
                flush=True,
            )
            return outcome.exit_code, True

        mins_left = max(1, round(remaining_after / 60.0))
        sid = details.get("session_id")
        use_fresh = not sid
        nudge = (
            f"You have about {mins_left} minutes remaining in this {dur_label}-minute run. "
            "Keep playing, building, and growing your city — do not stop early; "
            "you will be told when the run is wrapping up."
        )
        prompt = resume_briefing(folders, details, nudge, fresh_context=use_fresh)
        current_run = AgentRun(
            task=prompt,
            system_prompt=current_run.system_prompt,
            workspace=folders.workspace,
            max_turns=current_run.max_turns,
            model=current_run.model,
            effort=current_run.effort,
            resume_session_id=sid,
        )
        is_resume = True
        print(f"Continuing {agent.name} ({mins_left} min remaining)...", flush=True)

    details = load_run_details(folders.logs)
    sid = details.get("session_id")
    use_fresh = not sid
    mode_note = "fresh context" if use_fresh else f"session {sid}"
    if scenario_result is not None:
        outcome_label = "VICTORY" if scenario_result["outcome"] == "win" else "DEFEAT"
        wrap_msg = (
            f"The scenario has ended ({outcome_label}: {scenario_result['reason']}). "
            "Do not make further changes to the city. Update your notes/ with a brief final summary and reflection "
            "(including anything about the tools that was confusing or got in your way), then write a concise final report and end your turn."
        )
        print(f"Scenario ended ({outcome_label}) — sending final reflection wrap-up to {agent.name} ({mode_note})...", flush=True)
    else:
        wrap_msg = WRAP_UP_MESSAGE
        print(f"Time's up ({dur_label} min elapsed) — sending wrap-up message to {agent.name} ({mode_note})...", flush=True)
    prompt = resume_briefing(folders, details, wrap_msg, fresh_context=use_fresh)
    wrap_run = AgentRun(
        task=prompt,
        system_prompt=current_run.system_prompt,
        workspace=folders.workspace,
        max_turns=current_run.max_turns,
        model=current_run.model,
        effort=current_run.effort,
        resume_session_id=sid,
    )
    wrap_outcome = run_agent(
        agent,
        wrap_run,
        folders,
        resuming=True,
        existing_details=details,
        fresh_context=use_fresh,
        timeout_seconds=WRAP_UP_GRACE_SECONDS,
        evolution=evolution,
        telemetry=telemetry,
    )
    details = load_run_details(folders.logs)
    _mark_run_completed(folders.logs, details)
    return wrap_outcome.exit_code, False


def finalize_telemetry(folders: RunFolders, telemetry: TelemetryRecorder | None) -> None:
    if telemetry is not None:
        try:
            wait_for_game_stats(folders, wait_seconds=30.0)
            telemetry.capture_snapshot("end")
            telemetry.dump_native_history()
        except GameNotReady:
            pass
    try:
        ok, count = upsert_run(folders.logs)
        if ok:
            print(f"Saved run summary & indexed {count} telemetry rows into runs/evals.db", flush=True)
    except Exception as exc:
        print(f"Skipped evals.db update: {exc}", file=sys.stderr, flush=True)


def finalize_auto_save(folders: RunFolders, *, enabled: bool, paused: bool = False) -> None:
    if not enabled:
        return
    try:
        wait_for_game_stats(folders, wait_seconds=30.0)
    except GameNotReady:
        return
    try:
        details = load_run_details(folders.logs)
        model = details.get("model")
        base_name = default_run_save_name(folders.run_id, model)
        if paused:
            save_name = f"{base_name}-paused"
            archive_file = folders.logs / "paused-city.crp"
        else:
            save_name = base_name
            archive_file = folders.logs / "final-city.crp"
        res = save_city(save_name, archive_to=archive_file)
        if paused:
            details["paused_save"] = res.get("save_name")
            details["paused_save_path"] = res.get("path")
        else:
            details["saved_city"] = res.get("save_name")
            details["saved_city_path"] = res.get("path")
        save_run_details(folders.logs, details)
        mb = int(res.get("size_bytes") or 0) / (1024 * 1024)
        label = "paused checkpoint" if paused else "finished city"
        print(f"Auto-saved {label}: {res.get('save_name')} ({mb:.1f} MB) + {archive_file.name}", flush=True)
    except SaveError as exc:
        print(f"Skipped auto-save: {exc}", file=sys.stderr, flush=True)


def finalize_cinema(
    folders: RunFolders,
    evolution: EvolutionRecorder | None,
    telemetry: TelemetryRecorder | None = None,
) -> None:
    if evolution is None:
        return
    try:
        wait_for_game_stats(folders, wait_seconds=45.0)
    except GameNotReady:
        return
    traffic_pct = None
    if telemetry is not None and telemetry.last_sample and telemetry.last_sample.get("traffic_flow_pct") is not None:
        traffic_pct = int(telemetry.last_sample["traffic_flow_pct"])
    if evolution._manifest.get("frames"):
        evolution.capture(force=True, traffic_flow_pct=traffic_pct)
    try:
        plates = capture_report_card_plates(folders.logs)
        if plates:
            print(f"Saved {len(plates)} visual report-card plates in {folders.logs / 'snapshots'}", flush=True)
    except CinemaError as exc:
        print(f"Skipped visual report-card plates: {exc}", file=sys.stderr, flush=True)
    frame_count = len(evolution._manifest.get("frames") or [])
    if frame_count >= 2:
        try:
            evo_mp4 = build_evolution_video(folders.logs)
            if evo_mp4 is not None:
                print(f"Saved evolution timelapse ({frame_count} frames): {evo_mp4}", flush=True)
        except CinemaError as exc:
            print(f"Skipped evolution timelapse: {exc}", file=sys.stderr, flush=True)
        try:
            traffic_mp4 = build_traffic_evolution_video(folders.logs)
            if traffic_mp4 is not None:
                print(f"Saved traffic heatmap timelapse: {traffic_mp4}", flush=True)
        except CinemaError as exc:
            print(f"Skipped traffic heatmap timelapse: {exc}", file=sys.stderr, flush=True)
        try:
            print("Filming 14s 1080p live-traffic 3D city walkthrough...", flush=True)
            tour_mp4 = record_walkthrough(folders.logs / "walkthrough.mp4")
            print(f"Saved 3D walkthrough video: {tour_mp4}", flush=True)
        except CinemaError as exc:
            print(f"Skipped 3D walkthrough video: {exc}", file=sys.stderr, flush=True)
        try:
            tile_evos = build_tile_evolution_videos(folders.logs)
            if tile_evos:
                print(f"Saved {len(tile_evos)} per-tile evolution timelapses in {folders.logs / 'tile-evolution'}", flush=True)
            mosaic_evo = build_mosaic_evolution_video(folders.logs)
            if mosaic_evo is not None:
                print(f"Saved stitched satellite evolution timelapse: {mosaic_evo}", flush=True)
        except CinemaError as exc:
            print(f"Skipped tile-by-tile evolution timelapses: {exc}", file=sys.stderr, flush=True)
        try:
            sat_mosaic = capture_tile_mosaic(folders.logs / "mosaic-satellite.jpg", overlay="plain")
            print(f"Saved stitched 4K satellite mosaic: {sat_mosaic}", flush=True)
            tr_mosaic = capture_tile_mosaic(folders.logs / "mosaic-traffic.jpg", overlay="traffic")
            print(f"Saved stitched 4K traffic mosaic: {tr_mosaic}", flush=True)
        except CinemaError as exc:
            print(f"Skipped stitched 4K mosaics: {exc}", file=sys.stderr, flush=True)
        try:
            print("Filming tile-by-tile close-up 1080p 3D walkthrough...", flush=True)
            tile_tour_mp4 = record_tile_walkthrough(folders.logs / "tile-tour.mp4")
            print(f"Saved tile-by-tile 3D walkthrough: {tile_tour_mp4}", flush=True)
        except CinemaError as exc:
            print(f"Skipped tile-by-tile 3D walkthrough: {exc}", file=sys.stderr, flush=True)
    try:
        upsert_run(folders.logs)
    except Exception:
        pass


IMAGE_EXTENSIONS = {".png", ".jpg", ".jpeg", ".webp"}


def handle_stream_event(
    agent: AgentCli, line: str, folders: RunFolders, details: dict, session_index: int
) -> None:
    try:
        event = json.loads(line)
    except json.JSONDecodeError:
        return
    if not isinstance(event, dict):
        return
    if sid := agent.session_id(event):
        update_session_id(folders.logs, details, sid)
    snapshot_viewed_image(event, folders, session_index)
    for output in agent.progress_lines(event):
        print(output)


def snapshot_viewed_image(event: dict, folders: RunFolders, session_index: int) -> None:
    if event.get("event") != "step_update":
        return
    update = event.get("step_update")
    if not isinstance(update, dict):
        return
    if update.get("step_type") != "tool" or update.get("tool_name") != "read_file":
        return
    step_index = update.get("step_index")
    params = (update.get("tool_info") or {}).get("parameters") or {}
    raw_path = params.get("Path")
    if step_index is None or not isinstance(raw_path, str) or not raw_path:
        return
    suffix = Path(raw_path).suffix.lower()
    if suffix not in IMAGE_EXTENSIONS:
        return
    dest = folders.logs / "viewed-images" / f"s{session_index}-step-{step_index}{suffix}"
    if dest.exists():
        return
    src = Path(raw_path)
    if not src.is_absolute():
        src = folders.workspace / src
    if not src.is_file():
        return
    try:
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dest)
    except OSError:
        pass


def stop_if_exposed(agent: AgentCli, first_line: str, process: subprocess.Popen, container_name: str) -> bool:
    try:
        first_event = json.loads(first_line)
    except json.JSONDecodeError:
        first_event = {}
    if not isinstance(first_event, dict):
        first_event = {}
    exposures = agent.exposures(first_event)
    if not exposures:
        return False
    kill_container(container_name)
    process.kill()
    print("Stopped the run: the agent could see things it shouldn't.", file=sys.stderr)
    for exposure in exposures:
        print(f"  {exposure}", file=sys.stderr)
    return True


def record_bailout_if_offered(folders: RunFolders) -> None:
    bailout_path = folders.game_state / BAILOUT_FILE
    if not bailout_path.exists():
        return
    bailout = json.loads(bailout_path.read_text())
    details = load_run_details(folders.logs)
    details["ended"] = "bailout"
    details["bailout"] = bailout
    save_run_details(folders.logs, details)
    print(f"Run ended: the game offered a bailout on {bailout['date']}.", flush=True)


def parse_arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Let an agent CLI play Cities: Skylines through csai.")
    parser.add_argument("--agent", choices=sorted(AGENTS), default="claude-code")
    parser.add_argument("--task", type=Path, default=PROMPTS / "smoke-test.md", help="file with the first message to the agent")
    parser.add_argument("--system-prompt", type=Path, default=PROMPTS / "system.md", help="file added to the agent's own system prompt")
    parser.add_argument("--model", help="model for the agent CLI to use; its own default if left out")
    parser.add_argument(
        "--effort",
        choices=("low", "medium", "high", "xhigh", "max"),
        help="reasoning effort level for the agent CLI (low, medium, high, xhigh, max)",
    )
    parser.add_argument("--max-turns", type=int, help="stop after this many turns; no limit if left out")
    parser.add_argument(
        "--duration-minutes",
        type=float,
        help="keep running for this many minutes (auto-continuing if the model stops early), then send a final wrap-up message",
    )
    parser.add_argument("--resume", metavar="RUN", help="resume an existing run by run id or path, keeping its workspace, notes/ and game state")
    parser.add_argument("--message", help="follow-up prompt when using --resume (default asks the agent to check notes/ and continue)")
    parser.add_argument("--fresh-context", action="store_true", help="with --resume, start a new conversation while keeping the same notes/ folder and run logs")
    parser.add_argument("--no-cinema", action="store_true", help="disable automatic neutral evolution timelapse and end-of-run 3D walkthrough video")
    parser.add_argument("--load-save", metavar="SAVE", help="reload this Cities: Skylines save before starting the run (for reproducible batch evals)")
    parser.add_argument("--win-pop", type=int, help="scenario win condition: population strictly above this threshold")
    parser.add_argument("--win-traffic", type=int, help="scenario win condition: average traffic flow %% strictly above this threshold")
    parser.add_argument("--lose-pop", type=int, help="scenario lose condition: population strictly below this threshold")
    parser.add_argument("--max-game-days", type=float, help="scenario lose/stop condition: in-game days elapsed from start date")
    parser.add_argument("--no-auto-save", action="store_true", help="disable automatic end-of-run city .crp save")
    parser.add_argument("--dry-run", action="store_true", help="print the command instead of starting the agent")
    args = parser.parse_args()
    if args.duration_minutes is not None and args.duration_minutes <= 0:
        parser.error("--duration-minutes must be positive")
    if args.fresh_context and not args.resume:
        parser.error("--fresh-context can only be used with --resume")
    if args.message and not args.resume:
        parser.error("--message can only be used with --resume")
    return args


def run_resumed(arguments: argparse.Namespace) -> int:
    try:
        run_logs = resolve_run_folder(arguments.resume)
    except GameNotReady as problem:
        print(f"Can't resume: {problem}", file=sys.stderr)
        return 1

    details = load_run_details(run_logs)
    if details.get("ended") == "bailout" or (run_logs / "game-state" / BAILOUT_FILE).exists():
        print("Can't resume: this run already ended with a bailout.", file=sys.stderr)
        return 1

    agent_name = details.get("agent")
    if agent_name not in AGENTS:
        print(f"Can't resume: unknown agent '{agent_name}' in {run_logs / 'run.json'}.", file=sys.stderr)
        return 1
    agent = AGENTS[agent_name]

    if not arguments.dry_run:
        if problem := missing_sandbox():
            print(f"Can't resume {agent.name}: {problem}", file=sys.stderr)
            return 1
        if missing := agent.missing_setup():
            print(f"Can't resume {agent.name}: {missing}", file=sys.stderr)
            return 1

    if not arguments.dry_run and arguments.load_save:
        save_to_load = arguments.load_save
        if save_to_load == "checkpoint":
            save_to_load = details.get("paused_save") or details.get("saved_city") or ""
            if not save_to_load:
                print("Can't resume with --load-save checkpoint: no paused_save or saved_city recorded in run.json.", file=sys.stderr)
                return 1
        print(f"Loading checkpoint save '{save_to_load}'...", flush=True)
        try:
            loaded = load_save_and_wait(save_to_load)
            st = loaded["stats"]
            print(
                f"Loaded '{loaded['loaded']}' ({st.get('date')}, pop {st.get('population')}, paused={st.get('paused')})",
                flush=True,
            )
        except SaveError as exc:
            print(f"Can't load save '{save_to_load}': {exc}", file=sys.stderr)
            return 1

    effective_duration = arguments.duration_minutes
    saved_remaining = details.get("remaining_seconds")
    if effective_duration is None and isinstance(saved_remaining, (int, float)) and saved_remaining > 30:
        effective_duration = round(saved_remaining / 60.0, 2)
        print(f"Auto-resuming remaining time budget from run.json: {effective_duration:g} min", flush=True)

    prior_sid = details.get("session_id")
    use_fresh = arguments.fresh_context or not prior_sid
    if not arguments.fresh_context and not prior_sid:
        print("Note: no prior CLI session ID was recorded for this run; resuming with a fresh context and the existing notes/ folder.", flush=True)

    folders = restore_run_folders(run_logs, dry_run=arguments.dry_run)
    message = arguments.message or DEFAULT_RESUME_MESSAGE
    try:
        prompt = message if arguments.dry_run else resume_briefing(folders, details, message, fresh_context=use_fresh)
    except GameNotReady as problem:
        print(f"Can't resume: {problem}", file=sys.stderr)
        if not arguments.dry_run:
            folders.keep_workspace()
        return 1

    run = AgentRun(
        task=prompt,
        system_prompt=details.get("system_prompt") or arguments.system_prompt.read_text(),
        workspace=folders.workspace,
        max_turns=arguments.max_turns,
        model=arguments.model or details.get("model"),
        effort=arguments.effort or details.get("effort"),
        resume_session_id=None if use_fresh else prior_sid,
    )
    if arguments.dry_run:
        command = sandbox_command(agent, run, folders, "<gateway>", 47800, f"csai-{folders.run_id}-resume")
        print(shlex.join(command))
        return 0

    telemetry = TelemetryRecorder(folders.logs)
    telemetry.capture_snapshot("resume")
    saved_rules = details.get("scenario_rules") if isinstance(details.get("scenario_rules"), dict) else {}
    scenario_rules = ScenarioRules(
        win_pop=arguments.win_pop if arguments.win_pop is not None else saved_rules.get("win_pop"),
        win_traffic=arguments.win_traffic if arguments.win_traffic is not None else saved_rules.get("win_traffic"),
        lose_pop=arguments.lose_pop if arguments.lose_pop is not None else saved_rules.get("lose_pop"),
        max_game_days=arguments.max_game_days if arguments.max_game_days is not None else saved_rules.get("max_game_days"),
        start_game_date=_parse_cs_date(saved_rules.get("start_game_date")),
    )
    evolution = None if arguments.no_cinema else EvolutionRecorder(folders.logs)
    mode_note = "fresh context" if use_fresh else f"session {prior_sid}"
    print(f"Resuming {agent.name} ({mode_note}); logs in {folders.logs}", flush=True)
    exit_code = 1
    paused_early = False
    interrupted = False
    try:
        exit_code, paused_early = run_with_optional_duration(
            agent,
            run,
            folders,
            duration_minutes=effective_duration,
            resuming=True,
            existing_details=details,
            fresh_context=use_fresh,
            evolution=evolution,
            telemetry=telemetry,
            scenario_rules=scenario_rules if scenario_rules.active else None,
        )
        return exit_code
    except KeyboardInterrupt:
        interrupted = True
        raise
    finally:
        record_bailout_if_offered(folders)
        finalize_telemetry(folders, telemetry)
        if not interrupted:
            finalize_auto_save(folders, enabled=not arguments.no_auto_save, paused=paused_early)
            if not paused_early:
                finalize_cinema(folders, evolution, telemetry)
        folders.keep_workspace()


def main() -> int:
    arguments = parse_arguments()
    if arguments.resume:
        return run_resumed(arguments)

    agent = AGENTS[arguments.agent]
    if not arguments.dry_run:
        if problem := missing_sandbox():
            print(f"Can't start {agent.name}: {problem}", file=sys.stderr)
            return 1
        if missing := agent.missing_setup():
            print(f"Can't start {agent.name}: {missing}", file=sys.stderr)
            return 1

    if not arguments.dry_run and arguments.load_save:
        print(f"Loading benchmark save '{arguments.load_save}'...", flush=True)
        try:
            loaded = load_save_and_wait(arguments.load_save)
            st = loaded["stats"]
            print(
                f"Loaded '{loaded['loaded']}' ({st.get('date')}, pop {st.get('population')}, paused={st.get('paused')})",
                flush=True,
            )
        except SaveError as exc:
            print(f"Can't load save '{arguments.load_save}': {exc}", file=sys.stderr)
            return 1

    folders = create_run_folders(agent)
    try:
        opening = BRIEFING_AT_DRY_RUN if arguments.dry_run else briefing(folders)
    except GameNotReady as problem:
        print(f"Can't start: {problem}", file=sys.stderr)
        folders.discard()
        return 1
    run = AgentRun(
        task=f"{opening}\n\n---\n\n{arguments.task.read_text()}",
        system_prompt=arguments.system_prompt.read_text(),
        workspace=folders.workspace,
        max_turns=arguments.max_turns,
        model=arguments.model,
        effort=arguments.effort,
    )
    if arguments.dry_run:
        command = sandbox_command(agent, run, folders, "<gateway>", 47800, f"csai-{folders.run_id}")
        print(shlex.join(command))
        folders.discard()
        return 0
    telemetry = TelemetryRecorder(folders.logs)
    start_sample = telemetry.capture_snapshot("start")
    start_traffic_pct = int(start_sample["traffic_flow_pct"]) if (start_sample and start_sample.get("traffic_flow_pct") is not None) else None
    scenario_rules = ScenarioRules(
        win_pop=arguments.win_pop,
        win_traffic=arguments.win_traffic,
        lose_pop=arguments.lose_pop,
        max_game_days=arguments.max_game_days,
        start_game_date=_parse_cs_date(start_sample.get("game_date") if start_sample else None),
    )
    evolution = None if arguments.no_cinema else EvolutionRecorder(folders.logs)
    if evolution is not None:
        evolution.capture(force=True, traffic_flow_pct=start_traffic_pct)
    print(f"Running {agent.name}; logs in {folders.logs}", flush=True)
    if scenario_rules.active:
        print(f"Scenario rules active: {scenario_rules.to_dict()}", flush=True)
    exit_code = 1
    paused_early = False
    interrupted = False
    try:
        exit_code, paused_early = run_with_optional_duration(
            agent,
            run,
            folders,
            duration_minutes=arguments.duration_minutes,
            evolution=evolution,
            telemetry=telemetry,
            task_file=arguments.task.name,
            scenario_rules=scenario_rules if scenario_rules.active else None,
        )
        if scenario_rules.active and (folders.logs / "run.json").exists():
            d = load_run_details(folders.logs)
            d["scenario_rules"] = scenario_rules.to_dict()
            save_run_details(folders.logs, d)
        return exit_code
    except KeyboardInterrupt:
        interrupted = True
        raise
    finally:
        record_bailout_if_offered(folders)
        finalize_telemetry(folders, telemetry)
        if not interrupted:
            finalize_auto_save(folders, enabled=not arguments.no_auto_save, paused=paused_early)
            if not paused_early:
                finalize_cinema(folders, evolution, telemetry)
        folders.keep_workspace()


if __name__ == "__main__":
    sys.exit(main())
