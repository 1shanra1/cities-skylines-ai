from dataclasses import dataclass

FIELD_SEPARATOR = "\t"
IN_THE_WAY = "in the way"
DEMOLISHED = "demolished"
MOST_LISTED = 10
KIND_WORDS = {
    "building": ("building", "buildings"),
    "segment": ("network segment", "network segments"),
    "junction": ("network junction", "network junctions"),
}


@dataclass(frozen=True)
class Collision:
    verdict: str
    kind: str
    id: int
    name: str
    x: float
    z: float

    def describe(self) -> str:
        where = f"({self.x:.1f}, {self.z:.1f})"
        if self.kind == "building":
            return f"{self.name} {where}"
        return f"{self.name} {self.kind} {self.id} {where}"


def parse_collisions(rows: list[str]) -> list[Collision]:
    collisions = []
    for row in rows:
        verdict, kind, id, name, x, z = row.split(FIELD_SEPARATOR)
        collisions.append(Collision(verdict, kind, int(id), name, float(x), float(z)))
    return collisions


def collision_lines(rows: list[str], preview: bool, refused: bool) -> list[str]:
    collisions = parse_collisions(rows)
    in_the_way = [collision for collision in collisions if collision.verdict == IN_THE_WAY]
    demolished = [collision for collision in collisions if collision.verdict == DEMOLISHED]
    lines = []
    if in_the_way:
        lines.append(f"In the way: {listed(in_the_way)}.")
    if demolished and not refused:
        verb = "It would demolish" if preview else "Demolished"
        lines.append(f"{verb} {counted(demolished)}: {listed(demolished)}.")
    return lines


def counted(collisions: list[Collision]) -> str:
    parts = []
    for kind, (one, many) in KIND_WORDS.items():
        count = sum(1 for collision in collisions if collision.kind == kind)
        if count:
            parts.append(f"{count} {one if count == 1 else many}")
    return " and ".join(parts)


def listed(collisions: list[Collision]) -> str:
    shown = ", ".join(collision.describe() for collision in collisions[:MOST_LISTED])
    if len(collisions) > MOST_LISTED:
        shown += f", and {len(collisions) - MOST_LISTED} more"
    return shown
