import argparse
import json
import os
import shlex
import shutil
import subprocess
import sys
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

from agents import AGENTS, AgentCli, AgentRun, minimal_environment
from problems import STATE_FOLDER_VARIABLE

REPOSITORY = Path(__file__).resolve().parent.parent
PROMPTS = REPOSITORY / "harness" / "prompts"
RUNS = REPOSITORY / "runs"
LIVE_RUNS = Path("/private/tmp/agent-runs")
GAME_CLI = REPOSITORY / "harness" / "csai.py"
PREVIEW_CHARACTERS = 160
START_MAP = "start-map.png"
BRIEFING_AT_DRY_RUN = "(the start-of-run briefing is read from the game when the run starts)"


class GameNotReady(Exception):
    pass


@dataclass(frozen=True)
class RunFolders:
    logs: Path
    live: Path

    @property
    def workspace(self) -> Path:
        return self.live / "workspace"

    @property
    def game_cli(self) -> Path:
        return self.live / "bin"

    @property
    def game_state(self) -> Path:
        return self.live / "game-state"

    def keep_workspace(self) -> None:
        shutil.move(self.workspace, self.logs / "workspace")
        shutil.rmtree(self.live)

    def discard(self) -> None:
        shutil.rmtree(self.logs)
        shutil.rmtree(self.live)


def create_run_folders(agent: AgentCli) -> RunFolders:
    run_id = f"{datetime.now():%Y%m%d-%H%M%S}-{agent.name}"
    folders = RunFolders(logs=RUNS / run_id, live=LIVE_RUNS / run_id)
    folders.logs.mkdir(parents=True)
    folders.workspace.mkdir(parents=True)
    install_game_cli(folders.game_cli)
    return folders


def install_game_cli(bin_folder: Path) -> None:
    bin_folder.mkdir()
    launcher = bin_folder / "csai"
    launcher.write_text(
        "#!/bin/sh\n"
        f'exec uv run --quiet --project {shlex.quote(str(REPOSITORY))} python {shlex.quote(str(GAME_CLI))} "$@"\n'
    )
    launcher.chmod(0o755)


def agent_environment(agent: AgentCli, folders: RunFolders) -> dict[str, str]:
    environment = minimal_environment() | agent.environment()
    environment["PATH"] = f"{folders.game_cli}{os.pathsep}{environment['PATH']}"
    environment[STATE_FOLDER_VARIABLE] = str(folders.game_state)
    return environment


def briefing(agent: AgentCli, folders: RunFolders) -> str:
    stats = run_game_cli(agent, folders, "stats")
    overview = run_game_cli(agent, folders, "map", "--out", START_MAP)
    return "\n\n".join([
        "START OF GAME. The city is loaded and paused.",
        stats,
        f"The start map is saved as {START_MAP}.\n{overview}",
    ])


def run_game_cli(agent: AgentCli, folders: RunFolders, *arguments: str) -> str:
    result = subprocess.run([str(folders.game_cli / "csai"), *arguments], cwd=folders.workspace,
                            env=agent_environment(agent, folders), capture_output=True, text=True)
    if result.returncode != 0:
        raise GameNotReady(result.stderr.strip())
    return result.stdout.strip()


def run_agent(agent: AgentCli, run: AgentRun, folders: RunFolders) -> int:
    command = agent.command(run)
    record(folders.logs, agent, run, command)
    with (folders.logs / "transcript.jsonl").open("w") as transcript, (folders.logs / "stderr.log").open("w") as errors:
        process = subprocess.Popen(
            command, cwd=run.workspace, env=agent_environment(agent, folders),
            stdout=subprocess.PIPE, stderr=errors, text=True,
        )
        for number, line in enumerate(process.stdout):
            transcript.write(line)
            transcript.flush()
            if number == 0 and stop_if_exposed(agent, line, process):
                return 1
            show_progress(line)
        return process.wait()


def stop_if_exposed(agent: AgentCli, first_line: str, process: subprocess.Popen) -> bool:
    exposures = agent.exposures(json.loads(first_line))
    if not exposures:
        return False
    process.kill()
    print("Stopped the run: the agent could see things it shouldn't.", file=sys.stderr)
    for exposure in exposures:
        print(f"  {exposure}", file=sys.stderr)
    return True


def record(run_folder: Path, agent: AgentCli, run: AgentRun, command: list[str]) -> None:
    details = {
        "agent": agent.name,
        "started": datetime.now().isoformat(timespec="seconds"),
        "max_turns": run.max_turns,
        "model": run.model or agent.model,
        "task": run.task,
        "system_prompt": run.system_prompt,
        "command": command,
    }
    (run_folder / "run.json").write_text(json.dumps(details, indent=2))


def show_progress(line: str) -> None:
    try:
        event = json.loads(line)
    except json.JSONDecodeError:
        return
    for block in event.get("message", {}).get("content", []) if isinstance(event.get("message"), dict) else []:
        if block.get("type") == "text":
            print(f"  says: {shorten(block['text'])}")
        elif block.get("type") == "tool_use":
            print(f"  runs: {shorten(json.dumps(block.get('input')))}")
        elif block.get("type") == "tool_result":
            print(f"  gets: {shorten(str(block.get('content')))}")
    if event.get("type") == "result":
        print(f"  finished: {event.get('subtype')}, {event.get('num_turns')} turns, about ${event.get('total_cost_usd', 0):.2f} at API prices (not billed on a subscription)")


def shorten(text: str) -> str:
    single_line = " ".join(text.split())
    return single_line if len(single_line) <= PREVIEW_CHARACTERS else single_line[:PREVIEW_CHARACTERS] + "…"


def parse_arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Let an agent CLI play Cities: Skylines through csai.")
    parser.add_argument("--agent", choices=sorted(AGENTS), default="claude-code")
    parser.add_argument("--task", type=Path, default=PROMPTS / "smoke-test.md", help="file with the first message to the agent")
    parser.add_argument("--system-prompt", type=Path, default=PROMPTS / "system.md", help="file added to the agent's own system prompt")
    parser.add_argument("--model", help="model for the agent CLI to use; its own default if left out")
    parser.add_argument("--max-turns", type=int, help="stop after this many turns; no limit if left out")
    parser.add_argument("--dry-run", action="store_true", help="print the command instead of starting the agent")
    return parser.parse_args()


def main() -> int:
    arguments = parse_arguments()
    agent = AGENTS[arguments.agent]
    missing = agent.missing_setup()
    if missing and not arguments.dry_run:
        print(f"Can't start {agent.name}: {missing}", file=sys.stderr)
        return 1

    folders = create_run_folders(agent)
    try:
        opening = BRIEFING_AT_DRY_RUN if arguments.dry_run else briefing(agent, folders)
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
    )
    if arguments.dry_run:
        print(shlex.join(agent.command(run)))
        folders.discard()
        return 0
    print(f"Running {agent.name}; logs in {folders.logs}", flush=True)
    try:
        return run_agent(agent, run, folders)
    finally:
        folders.keep_workspace()


if __name__ == "__main__":
    sys.exit(main())
