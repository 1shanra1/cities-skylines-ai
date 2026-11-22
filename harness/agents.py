import json
import subprocess
from dataclasses import dataclass
from pathlib import Path
from typing import Protocol

from sandbox import CONTAINER_HOME, Mount, container_command

AGENT_CONFIG = Path.home() / ".agent-config" / "linux"
PREVIEW_CHARACTERS = 160


def shorten(text: str) -> str:
    single_line = " ".join(text.split())
    return single_line if len(single_line) <= PREVIEW_CHARACTERS else single_line[:PREVIEW_CHARACTERS] + "…"


@dataclass(frozen=True)
class AgentRun:
    task: str
    system_prompt: str
    workspace: Path
    max_turns: int | None
    model: str | None = None
    effort: str | None = None
    resume_session_id: str | None = None


class AgentCli(Protocol):
    name: str
    model: str
    config_folder: Path
    container_config_path: Path

    def command(self, run: AgentRun) -> list[str]: ...

    def environment(self) -> dict[str, str]: ...

    def login_command(self) -> list[str]: ...

    def login_environment(self) -> dict[str, str]: ...

    def missing_setup(self) -> str | None: ...

    def exposures(self, first_event: dict) -> list[str]: ...

    def session_id(self, event: dict) -> str | None: ...

    def progress_lines(self, event: dict) -> list[str]: ...


class ClaudeCode:
    name = "claude-code"
    model = "claude-opus-5-5"
    config_folder = AGENT_CONFIG / "claude-code"
    container_config_path = CONTAINER_HOME / ".claude"
    built_in_tools = "Bash,Read,Write,Edit"
    web_tools = ("WebSearch", "WebFetch")
    no_mcp_servers = '{"mcpServers": {}}'
    settings = {"disableClaudeAiConnectors": True, "autoMemoryEnabled": False}
    account_sync_off = {
        "ENABLE_CLAUDEAI_MCP_SERVERS": "false",
        "CLAUDE_CODE_SYNC_SKILLS": "0",
        "CLAUDE_CODE_SYNC_PLUGINS": "0",
        "CLAUDE_CODE_DISABLE_AUTO_MEMORY": "1",
    }

    def command(self, run: AgentRun) -> list[str]:
        resume = ["--resume", run.resume_session_id] if run.resume_session_id else []
        effort = ["--effort", run.effort] if run.effort else []
        return [
            "claude", *resume, "--print", run.task,
            "--model", run.model or self.model,
            *effort,
            "--append-system-prompt", run.system_prompt,
            "--output-format", "stream-json", "--verbose",
            *self.turn_limit(run),
            "--permission-mode", "bypassPermissions",
            "--tools", self.built_in_tools,
            "--disallowedTools", *self.web_tools,
            "--strict-mcp-config", "--mcp-config", self.no_mcp_servers,
            "--disable-slash-commands",
            "--settings", json.dumps(self.settings),
        ]

    def turn_limit(self, run: AgentRun) -> list[str]:
        return [] if run.max_turns is None else ["--max-turns", str(run.max_turns)]

    def environment(self) -> dict[str, str]:
        return {
            "CLAUDE_CONFIG_DIR": str(self.container_config_path),
            "BASH_DEFAULT_TIMEOUT_MS": "600000",
        } | self.account_sync_off

    def login_command(self) -> list[str]:
        return ["claude", "auth", "login"]

    def login_environment(self) -> dict[str, str]:
        return {}

    def exposures(self, first_event: dict) -> list[str]:
        if first_event.get("subtype") != "init":
            return ["the first event wasn't Claude Code's init event, so nothing could be checked"]
        found = []
        if first_event.get("mcp_servers"):
            found.append(f"MCP servers: {[server.get('name') for server in first_event['mcp_servers']]}")
        if first_event.get("skills"):
            found.append(f"skills: {first_event['skills']}")
        if first_event.get("memory_paths"):
            found.append(f"memory: {first_event['memory_paths']}")
        if set(first_event.get("tools") or []) != set(self.built_in_tools.split(",")):
            found.append(f"tools: {first_event.get('tools')}")
        return found

    def session_id(self, event: dict) -> str | None:
        sid = event.get("session_id")
        return sid if isinstance(sid, str) and sid else None

    def missing_setup(self) -> str | None:
        self.config_folder.mkdir(parents=True, exist_ok=True)
        check = container_command(
            ["claude", "auth", "status", "--json"],
            workdir=CONTAINER_HOME,
            mounts=[Mount(self.config_folder, self.container_config_path)],
            environment=self.environment(),
        )
        status = subprocess.run(check, capture_output=True, text=True)
        try:
            logged_in = status.returncode == 0 and json.loads(status.stdout).get("loggedIn")
        except json.JSONDecodeError:
            logged_in = False
        if logged_in:
            return None
        return ("its Linux eval config isn't logged in yet. Sign in once:\n"
                f"  uv run harness/sandbox.py login {self.name}")

    def progress_lines(self, event: dict) -> list[str]:
        lines = []
        blocks = event.get("message", {}).get("content", []) if isinstance(event.get("message"), dict) else []
        for block in blocks:
            if block.get("type") == "text":
                lines.append(f"  says: {shorten(block['text'])}")
            elif block.get("type") == "tool_use":
                lines.append(f"  runs: {shorten(json.dumps(block.get('input')))}")
            elif block.get("type") == "tool_result":
                lines.append(f"  gets: {shorten(str(block.get('content')))}")
        if event.get("type") == "result":
            lines.append(
                f"  finished: {event.get('subtype')}, {event.get('num_turns')} turns, "
                f"about ${event.get('total_cost_usd', 0):.2f} at API prices (not billed on a subscription)"
            )
        return lines


class Antigravity:
    name = "agy"
    model = "gemini-4-neon-high"
    config_folder = AGENT_CONFIG / "agy"
    container_config_path = CONTAINER_HOME

    def __init__(self) -> None:
        self._notes: dict[int, str] = {}

    def command(self, run: AgentRun) -> list[str]:
        effort = ["--effort", run.effort] if run.effort else []
        if run.resume_session_id:
            return [
                "agy", "--conversation", run.resume_session_id,
                "--print", run.task,
                "--model", run.model or self.model,
                *effort,
                "--output-format", "stream-json",
                "--dangerously-skip-permissions",
                "--disable-slash-commands",
            ]
        prompt = f"{run.system_prompt}\n\n---\n\n{run.task}" if run.system_prompt else run.task
        return [
            "agy", "--print", prompt,
            "--model", run.model or self.model,
            *effort,
            "--output-format", "stream-json",
            "--dangerously-skip-permissions",
            "--disable-slash-commands",
        ]

    def environment(self) -> dict[str, str]:
        return {"HOME": str(self.container_config_path)}

    def login_command(self) -> list[str]:
        return ["agy"]

    def login_environment(self) -> dict[str, str]:
        return {"SSH_CONNECTION": "1"}

    def exposures(self, first_event: dict) -> list[str]:
        if first_event.get("event") != "init":
            return ["the first event wasn't Antigravity's init event, so nothing could be checked"]
        found = []
        tools = (first_event.get("init") or {}).get("tools") or []
        mcp_tools = [tool for tool in tools if isinstance(tool, str) and tool.startswith("mcp_")]
        if mcp_tools:
            found.append(f"MCP tools: {mcp_tools}")
        gemini_dir = self.config_folder / ".gemini"
        if gemini_dir.is_dir():
            knowledge_dirs = [gemini_dir / "knowledge", *gemini_dir.glob("*/knowledge")]
            knowledge_files = [
                str(path.relative_to(gemini_dir))
                for folder in knowledge_dirs
                if folder.is_dir()
                for path in folder.rglob("*")
                if path.is_file()
            ]
            if knowledge_files:
                found.append(f"cross-run knowledge files: {knowledge_files[:5]}")
        return found

    def session_id(self, event: dict) -> str | None:
        for key in ("init", "result"):
            payload = event.get(key)
            if isinstance(payload, dict):
                cid = payload.get("conversation_id")
                if isinstance(cid, str) and cid:
                    return cid
        cid = event.get("conversation_id")
        return cid if isinstance(cid, str) and cid else None

    def missing_setup(self) -> str | None:
        self.config_folder.mkdir(parents=True, exist_ok=True)
        check = container_command(
            ["agy", "models"],
            workdir=CONTAINER_HOME,
            mounts=[Mount(self.config_folder, self.container_config_path)],
            environment=self.environment(),
        )
        status = subprocess.run(check, capture_output=True, text=True)
        if status.returncode == 0:
            return None
        return ("its Linux eval config isn't logged in yet. Sign in once:\n"
                f"  uv run harness/sandbox.py login {self.name}")

    def progress_lines(self, event: dict) -> list[str]:
        kind = event.get("event")
        if kind == "step_update":
            return self._step_lines(event["step_update"])
        if kind == "result":
            return [self._result_line(event["result"])]
        return []

    def _step_lines(self, update: dict) -> list[str]:
        step_type = update.get("step_type")
        index = update.get("step_index", 0)
        state = update.get("state")
        done = state == "DONE"
        if step_type == "agent_response":
            if state in ("ERROR", "CANCELED", "FAILED"):
                self._notes.pop(index, None)
                return []
            if delta := update.get("text_delta"):
                self._notes[index] = self._notes.get(index, "") + delta
            if done:
                text = self._notes.pop(index, "")
                return [f"  says: {shorten(text)}"] if text.strip() else []
        if step_type == "tool" and done:
            return self._tool_lines(update)
        return []

    def _tool_lines(self, update: dict) -> list[str]:
        info = update.get("tool_info") or {}
        tool_name = update["tool_name"]
        params = info.get("parameters") or {}
        summary = params.get("CommandLine") or params.get("Path") or json.dumps(params)
        lines = [f"  runs: {shorten(f'{tool_name} {summary}')}"]
        error = info.get("error")
        error_text = error.get("message", "") if isinstance(error, dict) else (str(error) if error else "")
        output = error_text or info.get("output") or ""
        if output.strip():
            lines.append(f"  gets: {shorten(output)}")
        return lines

    def _result_line(self, payload: dict) -> str:
        parts = [str(payload.get("status") or "done")]
        if payload.get("num_turns") is not None:
            parts.append(f"{payload['num_turns']} turns")
        if payload.get("duration_seconds") is not None:
            parts.append(f"{payload['duration_seconds']:.1f}s")
        usage = payload.get("usage") if isinstance(payload.get("usage"), dict) else {}
        if usage.get("total_tokens") is not None:
            parts.append(f"{usage['total_tokens']:,} tokens")
        return f"  finished: {', '.join(parts)}"


AGENTS: dict[str, AgentCli] = {agent.name: agent for agent in [ClaudeCode(), Antigravity()]}
