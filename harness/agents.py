import json
import os
import shutil
import subprocess
from dataclasses import dataclass
from pathlib import Path
from typing import Protocol

AGENT_CONFIG = Path.home() / ".agent-config"
PASSED_THROUGH = ("HOME", "USER", "LOGNAME", "SHELL", "TMPDIR", "LANG", "TERM", "PATH")
PREVIEW_CHARACTERS = 160


def minimal_environment() -> dict[str, str]:
    return {name: os.environ[name] for name in PASSED_THROUGH if name in os.environ}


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


class AgentCli(Protocol):
    name: str
    model: str

    def command(self, run: AgentRun) -> list[str]: ...

    def environment(self) -> dict[str, str]: ...

    def missing_setup(self) -> str | None: ...

    def exposures(self, first_event: dict) -> list[str]: ...

    def progress_lines(self, event: dict) -> list[str]: ...


class ClaudeCode:
    name = "claude-code"
    model = "claude-opus-5-5"
    config_folder = AGENT_CONFIG / "claude-code"
    game_commands = "Bash(csai *)"
    workspace_files = ("Read(./**)", "Edit(./**)")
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
        return [
            "claude", "--print", run.task,
            "--model", run.model or self.model,
            "--append-system-prompt", run.system_prompt,
            "--output-format", "stream-json", "--verbose",
            *self.turn_limit(run),
            "--permission-mode", "dontAsk",
            "--tools", self.built_in_tools,
            "--allowedTools", self.game_commands, *self.workspace_files,
            "--disallowedTools", *self.web_tools,
            "--strict-mcp-config", "--mcp-config", self.no_mcp_servers,
            "--disable-slash-commands",
            "--settings", json.dumps(self.settings),
            "--no-session-persistence",
        ]

    def turn_limit(self, run: AgentRun) -> list[str]:
        return [] if run.max_turns is None else ["--max-turns", str(run.max_turns)]

    def environment(self) -> dict[str, str]:
        return {"CLAUDE_CONFIG_DIR": str(self.config_folder)} | self.account_sync_off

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

    def missing_setup(self) -> str | None:
        status = subprocess.run(["claude", "auth", "status", "--json"], env=minimal_environment() | self.environment(),
                                capture_output=True, text=True)
        if status.returncode == 0 and json.loads(status.stdout).get("loggedIn"):
            return None
        return ("its eval-only config folder isn't logged in. Log in once with your subscription:\n"
                f'  CLAUDE_CONFIG_DIR="{self.config_folder}" claude auth login')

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
    home_folder = AGENT_CONFIG / "agy"

    def __init__(self) -> None:
        self._notes: dict[int, str] = {}

    def command(self, run: AgentRun) -> list[str]:
        prompt = f"{run.system_prompt}\n\n---\n\n{run.task}" if run.system_prompt else run.task
        return [
            "agy", "--print", prompt,
            "--model", run.model or self.model,
            "--output-format", "stream-json",
            "--dangerously-skip-permissions",
            "--disable-slash-commands",
        ]

    def environment(self) -> dict[str, str]:
        return {"HOME": str(self.home_folder)}

    def exposures(self, first_event: dict) -> list[str]:
        if first_event.get("event") != "init":
            return ["the first event wasn't Antigravity's init event, so nothing could be checked"]
        init = first_event.get("init") if isinstance(first_event.get("init"), dict) else first_event
        tools = init.get("tools") or []
        mcp_tools = [tool for tool in tools if isinstance(tool, str) and tool.startswith("mcp_")]
        return [f"MCP tools: {mcp_tools}"] if mcp_tools else []

    def missing_setup(self) -> str | None:
        if shutil.which("agy") is None:
            return "agy CLI isn't installed or on PATH."
        sign_in = f'HOME="{self.home_folder}" agy'
        if not self.home_folder.exists():
            return ("its eval-only home folder isn't set up yet. Create it and sign in once:\n"
                    f'  mkdir -p "{self.home_folder}" && {sign_in}')
        status = subprocess.run(["agy", "models"], env=minimal_environment() | self.environment(),
                                capture_output=True, text=True)
        if status.returncode == 0:
            return None
        return ("its eval-only home folder isn't logged in. Sign in once:\n"
                f"  {sign_in}")

    def progress_lines(self, event: dict) -> list[str]:
        kind = event.get("event")
        if kind == "step_update":
            update = event.get("step_update") if isinstance(event.get("step_update"), dict) else event
            return self._step_lines(update)
        if kind == "result":
            payload = event.get("result") if isinstance(event.get("result"), dict) else event
            return [self._result_line(payload)]
        return []

    def _step_lines(self, update: dict) -> list[str]:
        step_type = update.get("step_type")
        index = update.get("step_index", 0)
        done = update.get("state") == "DONE"
        if step_type == "agent_response":
            if delta := update.get("text_delta"):
                self._notes[index] = self._notes.get(index, "") + delta
            if done:
                buffered = self._notes.pop(index, "")
                text = update.get("text") or buffered
                return [f"  says: {shorten(text)}"] if text.strip() else []
        if step_type == "tool" and done:
            return self._tool_lines(update)
        return []

    def _tool_lines(self, update: dict) -> list[str]:
        info = update.get("tool_info") if isinstance(update.get("tool_info"), dict) else {}
        tool_name = update.get("tool_name") or info.get("name") or info.get("tool_name") or "tool"
        args = info.get("parameters") or info.get("call") or {}
        if isinstance(args, dict):
            summary = (args.get("CommandLine") or args.get("command") or args.get("Path")
                       or args.get("file_path") or args.get("AbsolutePath") or json.dumps(args))
        else:
            summary = str(args)
        lines = [f"  runs: {shorten(f'{tool_name} {summary}')}"]
        result = info.get("error") or info.get("output") or info.get("result")
        if isinstance(result, dict):
            result = result.get("error") or result.get("output") or result.get("stdout") or json.dumps(result)
        if result is not None and str(result).strip():
            lines.append(f"  gets: {shorten(str(result))}")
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
