import math
from collections import defaultdict
from dataclasses import dataclass

FIELD_SEPARATOR = "\t"
CONTINUES_OUTSIDE = None


@dataclass(frozen=True)
class Segment:
    id: int
    start: int
    end: int
    type: str
    level: str
    one_way: bool
    flows_start_to_end: bool
    lanes: int
    length: float
    in_area: bool

    @property
    def look(self) -> tuple:
        return self.type, self.level, self.one_way, self.lanes

    def source(self) -> int:
        return self.start if self.flows_start_to_end else self.end

    def other_end(self, junction: int) -> int:
        return self.end if junction == self.start else self.start


@dataclass(frozen=True)
class Junction:
    id: int
    x: float
    z: float
    roads: int
    in_area: bool
    elevation: int = 0


@dataclass(frozen=True)
class Line:
    segments: tuple[Segment, ...]
    first: int | None
    last: int | None
    nearest_distance: float
    first_node: int = 0
    last_node: int = 0

    @property
    def id(self) -> int:
        return min(segment.id for segment in self.segments)

    @property
    def sample(self) -> Segment:
        return self.segments[0]

    @property
    def length(self) -> float:
        return sum(segment.length for segment in self.segments)


def parse_segments(rows: list[str]) -> list[Segment]:
    segments = []
    for row in rows:
        id, start, end, type, level, one_way, flows, lanes, length, in_area = row.split(FIELD_SEPARATOR)
        segments.append(Segment(int(id), int(start), int(end), type, level, one_way == "1", flows == "1", int(lanes),
                                float(length), in_area == "1"))
    return segments


def parse_junctions(rows: list[str]) -> dict[int, Junction]:
    junctions = {}
    for row in rows:
        id, x, z, roads, in_area, *rest = row.split(FIELD_SEPARATOR)
        elevation = int(rest[0]) if rest else 0
        junctions[int(id)] = Junction(int(id), float(x), float(z), int(roads), in_area == "1", elevation)
    return junctions


class NetworkGraph:
    def __init__(self, segments: list[Segment], junctions: dict[int, Junction], centre: tuple[float, float]):
        self.segments = segments
        self.junctions = junctions
        self.centre = centre
        self.at_junction: dict[int, list[Segment]] = defaultdict(list)
        for segment in segments:
            self.at_junction[segment.start].append(segment)
            self.at_junction[segment.end].append(segment)

    def lines(self) -> list[Line]:
        joined: set[int] = set()
        lines = []
        for segment in sorted(self.segments, key=lambda s: s.id):
            if segment.id in joined:
                continue
            joined.add(segment.id)
            ahead, last = self.walk(segment, segment.end, joined)
            behind, first = self.walk(segment, segment.start, joined)
            chain = tuple(reversed(behind)) + (segment,) + tuple(ahead)
            if any(piece.in_area for piece in chain):
                lines.append(self.oriented(chain, first, last))
        return sorted(lines, key=lambda line: line.nearest_distance)

    def single_segments(self) -> list[Line]:
        lines = [self.oriented((segment,), segment.start, segment.end) for segment in self.segments if segment.in_area]
        return sorted(lines, key=lambda line: line.nearest_distance)

    def walk(self, current: Segment, junction: int, joined: set[int]) -> tuple[list[Segment], int]:
        walked = []
        while (following := self.continuation(current, junction)) and following.id not in joined:
            joined.add(following.id)
            walked.append(following)
            current, junction = following, following.other_end(junction)
        return walked, junction

    def continuation(self, current: Segment, junction: int) -> Segment | None:
        here = self.at_junction[junction]
        if self.junctions[junction].roads != 2 or len(here) != 2:
            return None
        following = here[1] if here[0] is current else here[0]
        if following.look != current.look:
            return None
        if current.one_way and (current.source() == junction) == (following.source() == junction):
            return None
        return following

    def oriented(self, chain: tuple[Segment, ...], first: int, last: int) -> Line:
        if chain[0].one_way and chain[0].source() != first:
            chain, first, last = tuple(reversed(chain)), last, first
        return Line(chain, self.visible_end(first), self.visible_end(last), self.nearest(chain), first, last)

    def visible_end(self, junction: int) -> int | None:
        continues_beyond_area = self.junctions[junction].roads == 2 and len(self.at_junction[junction]) == 1
        return CONTINUES_OUTSIDE if continues_beyond_area else junction

    def nearest(self, chain: tuple[Segment, ...]) -> float:
        points = {junction for segment in chain for junction in (segment.start, segment.end)}
        return min(math.dist(self.centre, (self.junctions[j].x, self.junctions[j].z)) for j in points)
