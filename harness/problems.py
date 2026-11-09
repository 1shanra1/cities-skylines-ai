import json
import os
from collections import Counter, defaultdict
from dataclasses import asdict, dataclass
from pathlib import Path

FIELD_SEPARATOR = "\t"
STATE_FOLDER_VARIABLE = "CSAI_STATE_DIR"
DEFAULT_STATE_FOLDER = Path.home() / ".cache" / "csai"
STATE_FILE = "problems.json"
IDS_SHOWN_PER_STREET = 5
KIND_WORDS = {"building": "buildings", "segment": "road segments", "junction": "junctions"}


@dataclass(frozen=True)
class Problem:
    kind: str
    id: int
    name: str
    x: float
    z: float
    street: str
    severity: str
    text: str

    @property
    def key(self) -> tuple:
        return self.kind, self.id, self.text

    @property
    def heading(self) -> str:
        return f"{self.text} ({self.severity})"


def parse_problems(rows: list[str]) -> list[Problem]:
    problems = []
    for row in rows:
        kind, id, name, x, z, street, severity, text = row.split(FIELD_SEPARATOR)
        problems.append(Problem(kind, int(id), name, float(x), float(z), street or name, severity, text))
    return problems


def full_list(problems: list[Problem]) -> list[str]:
    things = {(problem.kind, problem.id) for problem in problems}
    counts = Counter(kind for kind, _ in things)
    summary = ", ".join(f"{counts[kind]} {word}" for kind, word in KIND_WORDS.items())
    lines = [f"Problems: {summary}."]
    for heading, group in grouped(problems).items():
        lines += ["", f"{heading}: {len(group)}"]
        for street, here in by_street(group).items():
            shown = ", ".join(f"{p.kind} {p.id} ({p.x:.0f}, {p.z:.0f})" for p in here[:IDS_SHOWN_PER_STREET])
            more = f", and {len(here) - IDS_SHOWN_PER_STREET} more" if len(here) > IDS_SHOWN_PER_STREET else ""
            lines.append(f"  {street}: {shown}{more}")
    return lines


def changes(before: list[Problem], now: list[Problem]) -> list[str]:
    before_keys = {problem.key for problem in before}
    now_keys = {problem.key for problem in now}
    appeared = [problem for problem in now if problem.key not in before_keys]
    cleared = [problem for problem in before if problem.key not in now_keys]
    if not appeared and not cleared:
        return []
    lines = ["Problem changes since your last csai command:"]
    lines += [f"  new      {summary(heading, group)}" for heading, group in grouped(appeared).items()]
    lines += [f"  cleared  {summary(heading, group)}" for heading, group in grouped(cleared).items()]
    return lines


def summary(heading: str, group: list[Problem]) -> str:
    streets = ", ".join(f"{street} {len(here)}" for street, here in by_street(group).items())
    return f"{heading}: {len(group)} ({streets})"


def grouped(problems: list[Problem]) -> dict[str, list[Problem]]:
    groups = defaultdict(list)
    for problem in problems:
        groups[problem.heading].append(problem)
    return dict(sorted(groups.items(), key=lambda item: -len(item[1])))


def by_street(problems: list[Problem]) -> dict[str, list[Problem]]:
    streets = defaultdict(list)
    for problem in problems:
        streets[problem.street].append(problem)
    return dict(sorted(streets.items(), key=lambda item: -len(item[1])))


def state_file() -> Path:
    return Path(os.environ.get(STATE_FOLDER_VARIABLE, DEFAULT_STATE_FOLDER)) / STATE_FILE


def last_reported() -> list[Problem]:
    path = state_file()
    if not path.exists():
        return []
    return [Problem(**fields) for fields in json.loads(path.read_text())]


def remember(problems: list[Problem]) -> None:
    path = state_file()
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps([asdict(problem) for problem in problems]))
