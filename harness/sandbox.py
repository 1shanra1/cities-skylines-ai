import argparse
import json
import os
import shutil
import socket
import subprocess
import sys
import threading
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path

from csai import DEFAULT_MOD_HOST, DEFAULT_MOD_PORT

HARNESS_DIR = Path(__file__).resolve().parent
CONTAINERFILE = HARNESS_DIR / "Containerfile"
IMAGE_NAME = "csai-agent"
CONTAINER_CSAI_DIR = Path("/opt/csai")
CONTAINER_HOME = Path("/home/agent")
CONTAINER_MEMORY = "2G"
HOST_ONLY_MODULES = {
    "agents.py",
    "cinema.py",
    "export_metrics.py",
    "run_agent.py",
    "sandbox.py",
    "saves.py",
    "telemetry.py",
    "view_runs.py",
}
HOST_ONLY_BRIDGE_COMMANDS = {
    b"telemetry",
    b"telemetry_drain",
    b"cinema_shot",
    b"cinema_tour",
    b"city_bounds",
    b"list_saves",
    b"save_city",
    b"load_save",
}


@dataclass(frozen=True)
class Mount:
    source: Path
    target: Path
    readonly: bool = False


class GameBridge:
    """Forwards container traffic on the private vmnet gateway to the game's loopback port."""

    def __init__(
        self,
        target_host: str = DEFAULT_MOD_HOST,
        target_port: int = DEFAULT_MOD_PORT,
        on_advance_time: Callable[[dict], None] | None = None,
    ) -> None:
        self._target = (target_host, target_port)
        self._on_advance_time = on_advance_time
        self._server: socket.socket | None = None
        self.host = ""
        self.port = 0

    def __enter__(self) -> "GameBridge":
        self.host = gateway_ip()
        self._server = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self._server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self._server.bind((self.host, 0))
        self.port = self._server.getsockname()[1]
        self._server.listen(16)
        threading.Thread(target=self._accept_loop, daemon=True).start()
        return self

    def __exit__(self, *_) -> None:
        if self._server:
            self._server.close()
            self._server = None

    def _accept_loop(self) -> None:
        assert self._server is not None
        while True:
            try:
                client, _ = self._server.accept()
            except OSError:
                return
            threading.Thread(target=self._forward, args=(client,), daemon=True).start()

    def _forward(self, client: socket.socket) -> None:
        upstream: socket.socket | None = None
        try:
            request = _read_line_bytes(client)
            if not request:
                return
            cmd = request.split(b"\t", 1)[0].strip()
            if cmd in HOST_ONLY_BRIDGE_COMMANDS:
                client.sendall(b'{"ok":false,"error":"command not permitted from sandbox"}\n')
                return
            upstream = socket.create_connection(self._target, timeout=10)
            upstream.settimeout(None)
            upstream.sendall(request)
            reply = _read_line_bytes(upstream)
            if self._on_advance_time is not None and cmd == b"advance_time" and reply.strip():
                try:
                    answer = json.loads(reply)
                except json.JSONDecodeError:
                    answer = None
                if isinstance(answer, dict) and answer.get("ok"):
                    try:
                        self._on_advance_time(answer)
                    except Exception:
                        pass
            if reply:
                client.sendall(reply)
        except OSError:
            pass
        finally:
            if upstream is not None:
                try:
                    upstream.close()
                except OSError:
                    pass
            try:
                client.close()
            except OSError:
                pass


def _read_line_bytes(sock: socket.socket) -> bytes:
    received = b""
    while not received.endswith(b"\n"):
        chunk = sock.recv(65536)
        if not chunk:
            break
        received += chunk
    return received


def _relay(source: socket.socket, destination: socket.socket) -> None:
    try:
        while chunk := source.recv(65536):
            destination.sendall(chunk)
    except OSError:
        pass
    finally:
        try:
            destination.shutdown(socket.SHUT_WR)
        except OSError:
            pass
        source.close()


def gateway_ip() -> str:
    result = subprocess.run(["container", "network", "inspect", "default"], capture_output=True, text=True, check=True)
    return json.loads(result.stdout)[0]["status"]["ipv4Gateway"]


def stage_csai_client(target: Path) -> None:
    target.mkdir(parents=True, exist_ok=True)
    for source in HARNESS_DIR.glob("*.py"):
        if source.name not in HOST_ONLY_MODULES:
            shutil.copy2(source, target / source.name)


def missing_sandbox() -> str | None:
    if shutil.which("container") is None:
        return "Apple container CLI isn't installed. Install it with: brew install container"
    status = subprocess.run(["container", "system", "status"], capture_output=True, text=True)
    if status.returncode != 0:
        return "Apple container service isn't running. Start it with: container system start"
    image = subprocess.run(["container", "image", "inspect", IMAGE_NAME], capture_output=True, text=True)
    if image.returncode != 0:
        return f"container image '{IMAGE_NAME}' isn't built yet. Build it with:\n  uv run harness/sandbox.py build"
    return None


def container_command(
    command: list[str],
    *,
    workdir: Path,
    mounts: list[Mount],
    environment: dict[str, str],
    name: str | None = None,
    interactive: bool = False,
) -> list[str]:
    args = ["container", "run", "--rm", "--init", "--memory", CONTAINER_MEMORY]
    if interactive:
        args += ["-i", "-t"]
    else:
        args += ["--progress", "none"]
    if name:
        args += ["--name", name]
    for mount in mounts:
        if mount.readonly:
            args += ["--mount", f"type=bind,source={mount.source},target={mount.target},readonly"]
        else:
            args += ["--volume", f"{mount.source}:{mount.target}"]
    args += ["-w", str(workdir)]
    for key, value in environment.items():
        args += ["-e", f"{key}={value}"]
    args.append(IMAGE_NAME)
    args.extend(command)
    return args


def stop_container(name: str, timeout: int = 5) -> None:
    subprocess.run(["container", "stop", "--time", str(timeout), name], capture_output=True, text=True)


def kill_container(name: str) -> None:
    subprocess.run(["container", "kill", name], capture_output=True, text=True)


def build_image(*, no_cache: bool = False) -> int:
    command = [
        "container", "build",
        "-t", IMAGE_NAME,
        "-f", str(CONTAINERFILE),
        "--build-arg", f"AGENT_UID={os.getuid()}",
        "--build-arg", f"AGENT_GID={os.getgid()}",
        *(["--no-cache"] if no_cache else []),
        str(HARNESS_DIR),
    ]
    return subprocess.run(command).returncode


def login_agent(agent_name: str) -> int:
    from agents import AGENTS

    if problem := missing_sandbox():
        print(f"Can't log in: {problem}", file=sys.stderr)
        return 1
    agent = AGENTS[agent_name]
    agent.config_folder.mkdir(parents=True, exist_ok=True)
    command = container_command(
        agent.login_command(),
        workdir=CONTAINER_HOME,
        mounts=[Mount(agent.config_folder, agent.container_config_path)],
        environment=agent.environment() | agent.login_environment(),
        interactive=True,
    )
    return subprocess.run(command).returncode


def parse_arguments() -> argparse.Namespace:
    from agents import AGENTS

    parser = argparse.ArgumentParser(description="Build and manage the Apple container sandbox for Cities: Skylines agents.")
    subparsers = parser.add_subparsers(dest="action", required=True)
    build_parser = subparsers.add_parser("build", help="build the csai-agent Linux ARM64 container image")
    build_parser.add_argument("--no-cache", action="store_true", help="rebuild without using cached layers")
    login_parser = subparsers.add_parser("login", help="sign into an agent CLI inside the Linux container")
    login_parser.add_argument("agent", choices=sorted(AGENTS))
    return parser.parse_args()


def main() -> int:
    arguments = parse_arguments()
    if arguments.action == "build":
        return build_image(no_cache=arguments.no_cache)
    return login_agent(arguments.agent)


if __name__ == "__main__":
    sys.exit(main())
