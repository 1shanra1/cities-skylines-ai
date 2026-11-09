import json
import os
import subprocess
from dataclasses import dataclass
from pathlib import Path
from typing import Protocol

AGENT_CONFIG = Path.home() / ".agent-config"
PASSED_THROUGH = ("HOME", "USER", "LOGNAME", "SHELL", "TMPDIR", "LANG", "TERM", "PATH")


def minimal_environment() -> dict[str, str]:
    return {name: os.environ[name] for name in PASSED_THROUGH if name in os.environ}


@dataclass(frozen=True)
class AgentRun:
    task: str
    system_prompt: str
    workspace: Path
    max_turns: int | None
    model: str | None = None


class AgentCli(Protocol):
    name: str

    def command(self, run: AgentRun) -> list[str]: ...

    def environment(self) -> dict[str, str]: ...

    def missing_setup(self) -> str | None: ...

    def exposures(self, first_event: dict) -> list[str]: ...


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


AGENTS: dict[str, AgentCli] = {agent.name: agent for agent in [ClaudeCode()]}
