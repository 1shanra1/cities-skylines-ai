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

from agents import AGENTS, AgentCli, AgentRun
from csai import BAILOUT_FILE, MOD_HOST_VARIABLE, MOD_PORT_VARIABLE
from problems import STATE_FOLDER_VARIABLE
from sandbox import (
    CONTAINER_CSAI_DIR,
    GameBridge,
    Mount,
    container_command,
    kill_container,
    missing_sandbox,
    stage_csai_client,
)

REPOSITORY = Path(__file__).resolve().parent.parent
PROMPTS = REPOSITORY / "harness" / "prompts"
RUNS = REPOSITORY / "runs"
LIVE_RUNS = Path("/private/tmp/agent-runs")
GAME_CLI = REPOSITORY / "harness" / "csai.py"
START_MAP = "start-map.png"
BRIEFING_AT_DRY_RUN = "(the start-of-run briefing is read from the game when the run starts)"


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
    def game_state(self) -> Path:
        return self.live / "game-state"

    @property
    def csai_client(self) -> Path:
        return self.live / "csai"

    def keep_workspace(self) -> None:
        shutil.move(self.workspace, self.logs / "workspace")
        shutil.rmtree(self.live)

    def discard(self) -> None:
        shutil.rmtree(self.logs)
        shutil.rmtree(self.live)


def create_run_folders(agent: AgentCli) -> RunFolders:
    run_id = f"{datetime.now():%Y%m%d-%H%M%S}-{agent.name}"
    folders = RunFolders(run_id=run_id, logs=RUNS / run_id, live=LIVE_RUNS / run_id)
    folders.logs.mkdir(parents=True)
    folders.workspace.mkdir(parents=True)
    folders.game_state.mkdir(parents=True)
    stage_csai_client(folders.csai_client)
    return folders


def briefing(folders: RunFolders) -> str:
    stats = run_game_cli(folders, "stats")
    overview = run_game_cli(folders, "map", "--out", START_MAP)
    return "\n\n".join([
        "START OF GAME. The city is loaded and paused.",
        stats,
        f"The start map is saved as {START_MAP}.\n{overview}",
    ])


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


def run_agent(agent: AgentCli, run: AgentRun, folders: RunFolders) -> int:
    container_name = f"csai-{folders.run_id}"
    with GameBridge() as bridge:
        command = sandbox_command(agent, run, folders, bridge.host, bridge.port, container_name)
        record(folders.logs, agent, run, agent.command(run), container_name)
        with (folders.logs / "transcript.jsonl").open("w") as transcript, (folders.logs / "stderr.log").open("w") as errors:
            process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=errors, text=True)
            try:
                assert process.stdout is not None
                for number, line in enumerate(process.stdout):
                    transcript.write(line)
                    transcript.flush()
                    if number == 0 and stop_if_exposed(agent, line, process, container_name):
                        return 1
                    show_progress(agent, line)
                return process.wait()
            except KeyboardInterrupt:
                kill_container(container_name)
                process.kill()
                raise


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


def record(run_folder: Path, agent: AgentCli, run: AgentRun, command: list[str], container_name: str) -> None:
    details = {
        "agent": agent.name,
        "started": datetime.now().isoformat(timespec="seconds"),
        "max_turns": run.max_turns,
        "model": run.model or agent.model,
        "container": container_name,
        "task": run.task,
        "system_prompt": run.system_prompt,
        "command": command,
    }
    (run_folder / "run.json").write_text(json.dumps(details, indent=2))


def record_bailout_if_offered(folders: RunFolders) -> None:
    bailout_path = folders.game_state / BAILOUT_FILE
    if not bailout_path.exists():
        return
    bailout = json.loads(bailout_path.read_text())
    run_file = folders.logs / "run.json"
    details = json.loads(run_file.read_text())
    details["ended"] = "bailout"
    details["bailout"] = bailout
    run_file.write_text(json.dumps(details, indent=2))
    print(f"Run ended: the game offered a bailout on {bailout['date']}.", flush=True)


def show_progress(agent: AgentCli, line: str) -> None:
    try:
        event = json.loads(line)
    except json.JSONDecodeError:
        return
    if isinstance(event, dict):
        for output in agent.progress_lines(event):
            print(output)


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
    if not arguments.dry_run:
        if problem := missing_sandbox():
            print(f"Can't start {agent.name}: {problem}", file=sys.stderr)
            return 1
        if missing := agent.missing_setup():
            print(f"Can't start {agent.name}: {missing}", file=sys.stderr)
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
    )
    if arguments.dry_run:
        command = sandbox_command(agent, run, folders, "<gateway>", 47800, f"csai-{folders.run_id}")
        print(shlex.join(command))
        folders.discard()
        return 0
    print(f"Running {agent.name}; logs in {folders.logs}", flush=True)
    try:
        return run_agent(agent, run, folders)
    finally:
        record_bailout_if_offered(folders)
        folders.keep_workspace()


if __name__ == "__main__":
    sys.exit(main())
