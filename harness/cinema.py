import argparse
import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
from datetime import datetime
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

from csai import DEFAULT_MOD_HOST, DEFAULT_MOD_PORT, FIELD_SEPARATOR, format_money

REPOSITORY = Path(__file__).resolve().parent.parent
RUNS = REPOSITORY / "runs"

EVOLUTION_WIDTH_PX = 1920
EVOLUTION_HEIGHT_PX = 1080
EVOLUTION_TILT = 46.0
EVOLUTION_ROTATION = 35.0
EVOLUTION_MIN_DAYS = 14.0
EVOLUTION_JPG_QUALITY = 90

TILE_SIZE_METRES = 1920.0
TILES_PER_SIDE = 5
MOSAIC_TILE_PX = 1280
MOSAIC_TILT = 90.0
MOSAIC_ROTATION = 0.0
MOSAIC_JPG_QUALITY = 94

TILE_TOUR_CLIP_SECONDS = 4.0
TILE_TOUR_HERO_SECONDS = 5.0
TILE_TOUR_XFADE_SECONDS = 0.5

TILE_EVO_PX = 1024
TILE_EVO_MIN_DAYS = 28.0
TILE_EVO_JPG_QUALITY = 90

TRAFFIC_TILT = 89.0
TRAFFIC_ROTATION = 0.0

PLATE_WIDTH_PX = 1600
PLATE_HEIGHT_PX = 900
PLATE_JPG_QUALITY = 94
REPORT_CARD_PLATES: list[tuple[str, str, str]] = [
    ("overhead.jpg", "plain", "Overhead View"),
    ("traffic.jpg", "traffic", "Traffic Heatmap"),
    ("pollution.jpg", "pollution", "Pollution"),
    ("noise.jpg", "noise_pollution", "Noise Pollution"),
    ("land_value.jpg", "land_value", "Land Value"),
    ("transport.jpg", "transport", "Public Transport"),
    ("districts.jpg", "districts", "Districts"),
]

WALKTHROUGH_WIDTH_PX = 1920
WALKTHROUGH_HEIGHT_PX = 1080
WALKTHROUGH_FPS = 30
WALKTHROUGH_DURATION_SECONDS = 14.0


class CinemaError(Exception):
    pass


def send_mod(*fields, host: str = DEFAULT_MOD_HOST, port: int = DEFAULT_MOD_PORT, timeout: float | None = 120.0) -> dict:
    request = FIELD_SEPARATOR.join(str(field) for field in fields)
    try:
        with socket.create_connection((host, port), timeout=10) as connection:
            connection.settimeout(timeout)
            connection.sendall(f"{request}\n".encode())
            received = b""
            while not received.endswith(b"\n"):
                chunk = connection.recv(65536)
                if not chunk:
                    break
                received += chunk
    except OSError as exc:
        raise CinemaError(f"Could not reach Cities: Skylines mod: {exc}") from exc
    if not received.strip():
        raise CinemaError("The game closed the connection without answering")
    answer = json.loads(received)
    if not answer.get("ok"):
        raise CinemaError(answer.get("error") or "Unknown mod error")
    return answer


def load_hud_font(size: int) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    candidates = [
        "/System/Library/Fonts/SFNS.ttf",
        "/System/Library/Fonts/SFNSText.ttf",
        "/System/Library/Fonts/HelveticaNeue.ttc",
        "/System/Library/Fonts/Supplemental/Arial Bold.ttf",
    ]
    for path in candidates:
        if os.path.exists(path):
            try:
                return ImageFont.truetype(path, size)
            except OSError:
                continue
    return ImageFont.load_default()


def format_signed_cashflow(cents: int) -> str:
    amount = round(cents / 100)
    if amount > 0:
        return f"+₡{amount:,}/wk"
    if amount < 0:
        return f"-₡{abs(amount):,}/wk"
    return "₡0/wk"


def stamp_hud_pill(
    image_path: Path,
    label: str,
    *,
    milestone: str | None = None,
    quality: int = EVOLUTION_JPG_QUALITY,
) -> None:
    with Image.open(image_path) as im:
        rgba = im.convert("RGBA")
        overlay = Image.new("RGBA", rgba.size, (0, 0, 0, 0))
        draw = ImageDraw.Draw(overlay)
        font = load_hud_font(20)
        badge_font = load_hud_font(18)

        pad_x, pad_y = 16, 10
        margin = 22
        bbox = draw.textbbox((0, 0), label, font=font)
        tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
        box_w = tw + pad_x * 2
        box_h = th + pad_y * 2
        x0 = margin
        y0 = margin

        draw.rounded_rectangle([x0, y0, x0 + box_w, y0 + box_h], radius=12, fill=(14, 18, 24, 200))
        draw.text((x0 + pad_x - bbox[0], y0 + pad_y - bbox[1]), label, font=font, fill=(242, 244, 248, 255))

        if milestone:
            m_text = f"Milestone: {milestone}"
            mb = draw.textbbox((0, 0), m_text, font=badge_font)
            mw, mh = mb[2] - mb[0], mb[3] - mb[1]
            mx0 = x0
            my0 = y0 + box_h + 8
            draw.rounded_rectangle([mx0, my0, mx0 + mw + pad_x * 2, my0 + mh + pad_y * 2], radius=10, fill=(224, 152, 28, 230))
            draw.text((mx0 + pad_x - mb[0], my0 + pad_y - mb[1]), m_text, font=badge_font, fill=(20, 16, 8, 255))

        combined = Image.alpha_composite(rgba, overlay).convert("RGB")
        combined.save(image_path, quality=quality)


def stamp_evolution_hud(
    image_path: Path,
    *,
    date_str: str,
    population: int,
    cashflow_cents: int,
    milestone: str | None = None,
) -> None:
    short_date = date_str.split(" ")[0] if date_str else ""
    label = f"{short_date}   ·   Pop {population:,}   ·   {format_signed_cashflow(cashflow_cents)}"
    stamp_hud_pill(image_path, label, milestone=milestone, quality=EVOLUTION_JPG_QUALITY)


def stamp_traffic_hud(
    image_path: Path,
    *,
    date_str: str,
    population: int,
    traffic_flow_pct: int | None,
    milestone: str | None = None,
) -> None:
    short_date = date_str.split(" ")[0] if date_str else ""
    flow_part = f"Traffic {traffic_flow_pct}%" if traffic_flow_pct is not None else "Traffic Heatmap"
    label = f"{flow_part}   ·   {short_date}   ·   Pop {population:,}"
    stamp_hud_pill(image_path, label, milestone=milestone, quality=EVOLUTION_JPG_QUALITY)


def evolution_camera_view(
    bounds: dict,
    prior_box: list[float] | None = None,
) -> tuple[float, float, float, float, float, list[float]]:
    """Frame the starting tile and expand monotonically only as actual buildings grow outside it."""
    min_x, max_x, min_z, max_z = prior_box if prior_box and len(prior_box) == 4 else [-960.0, 960.0, -960.0, 960.0]
    if int(bounds.get("built_count") or 0) > 0:
        pad = 240.0
        bmin_x = max(float(bounds["owned_min_x"]), float(bounds["built_min_x"]) - pad)
        bmax_x = min(float(bounds["owned_max_x"]), float(bounds["built_max_x"]) + pad)
        bmin_z = max(float(bounds["owned_min_z"]), float(bounds["built_min_z"]) - pad)
        bmax_z = min(float(bounds["owned_max_z"]), float(bounds["built_max_z"]) + pad)
        min_x = min(min_x, bmin_x)
        max_x = max(max_x, bmax_x)
        min_z = min(min_z, bmin_z)
        max_z = max(max_z, bmax_z)
    cx = (min_x + max_x) * 0.5
    cz = (min_z + max_z) * 0.5
    span = max(max_x - min_x, max_z - min_z, 1920.0)
    width = span * 1.06
    return cx, cz, width, EVOLUTION_ROTATION, EVOLUTION_TILT, [min_x, max_x, min_z, max_z]


def parse_game_date(date_str: str) -> datetime | None:
    if not date_str:
        return None
    for fmt in ("%Y-%m-%d %H:%M", "%Y-%m-%d"):
        try:
            return datetime.strptime(date_str.strip(), fmt)
        except ValueError:
            continue
    return None


class EvolutionRecorder:
    """Captures clean 16:9 3D isometric + top-down traffic evolution snapshots outside the agent's workspace."""

    def __init__(self, run_logs: Path, host: str = DEFAULT_MOD_HOST, port: int = DEFAULT_MOD_PORT) -> None:
        self.run_logs = run_logs.resolve()
        self.frames_dir = self.run_logs / "evolution"
        self.traffic_frames_dir = self.run_logs / "evolution-traffic"
        self.tile_frames_dir = self.run_logs / "evolution-tiles"
        self.manifest_path = self.frames_dir / "manifest.json"
        self.host = host
        self.port = port
        self._lock = threading.Lock()
        self._manifest = self._load_manifest()

    def _load_manifest(self) -> dict:
        if self.manifest_path.is_file():
            try:
                return json.loads(self.manifest_path.read_text())
            except json.JSONDecodeError:
                pass
        return {"last_date": None, "last_owned_tiles": None, "frames": []}

    def _save_manifest(self) -> None:
        self.frames_dir.mkdir(parents=True, exist_ok=True)
        tmp = self.manifest_path.with_suffix(".tmp.json")
        tmp.write_text(json.dumps(self._manifest, indent=2))
        tmp.replace(self.manifest_path)

    def capture(
        self,
        *,
        force: bool = False,
        milestone: str | None = None,
        traffic_flow_pct: int | None = None,
    ) -> Path | None:
        with self._lock:
            try:
                stats = send_mod("stats", host=self.host, port=self.port, timeout=15)
                bounds = send_mod("city_bounds", host=self.host, port=self.port, timeout=15)
            except CinemaError:
                return None

            now_date_str = stats.get("date") or ""
            owned_tiles = int(bounds.get("owned_tiles") or 1)
            if not force and not milestone:
                prev_date = parse_game_date(self._manifest.get("last_date") or "")
                curr_date = parse_game_date(now_date_str)
                same_tiles = self._manifest.get("last_owned_tiles") == owned_tiles
                if prev_date and curr_date and same_tiles:
                    elapsed_days = (curr_date - prev_date).total_seconds() / 86400.0
                    if elapsed_days < EVOLUTION_MIN_DAYS:
                        return None

            if traffic_flow_pct is None:
                try:
                    snap = send_mod("telemetry", "cinema_probe", host=self.host, port=self.port, timeout=15)
                    if snap.get("traffic_flow_pct") is not None:
                        traffic_flow_pct = int(snap["traffic_flow_pct"])
                except CinemaError:
                    traffic_flow_pct = None

            self.frames_dir.mkdir(parents=True, exist_ok=True)
            self.traffic_frames_dir.mkdir(parents=True, exist_ok=True)
            index = len(self._manifest["frames"])
            frame_path = self.frames_dir / f"frame_{index:04d}.jpg"
            traffic_frame_path = self.traffic_frames_dir / f"frame_{index:04d}.jpg"
            cx, cz, width, rot, tilt, camera_box = evolution_camera_view(bounds, self._manifest.get("camera_box"))
            try:
                send_mod(
                    "cinema_shot",
                    f"{cx:.1f}", f"{cz:.1f}", f"{width:.1f}", f"{rot:.1f}", f"{tilt:.1f}",
                    EVOLUTION_WIDTH_PX, EVOLUTION_HEIGHT_PX,
                    str(frame_path), EVOLUTION_JPG_QUALITY,
                    host=self.host, port=self.port, timeout=30,
                )
            except CinemaError:
                return None

            if not frame_path.is_file():
                return None

            pop = int(stats.get("population") or 0)
            try:
                stamp_evolution_hud(
                    frame_path,
                    date_str=now_date_str,
                    population=pop,
                    cashflow_cents=int(stats.get("cash_delta_cents") or 0),
                    milestone=milestone,
                )
            except OSError:
                pass

            # Capture paired straight-down traffic heatmap frame with identical footprint
            traffic_saved = False
            try:
                send_mod(
                    "cinema_shot",
                    f"{cx:.1f}", f"{cz:.1f}", f"{width:.1f}", f"{TRAFFIC_ROTATION:.1f}", f"{TRAFFIC_TILT:.1f}",
                    EVOLUTION_WIDTH_PX, EVOLUTION_HEIGHT_PX,
                    str(traffic_frame_path), EVOLUTION_JPG_QUALITY, "traffic",
                    host=self.host, port=self.port, timeout=35,
                )
                if traffic_frame_path.is_file():
                    stamp_traffic_hud(
                        traffic_frame_path,
                        date_str=now_date_str,
                        population=pop,
                        traffic_flow_pct=traffic_flow_pct,
                        milestone=milestone,
                    )
                    traffic_saved = True
            except (CinemaError, OSError):
                pass

            self._manifest["last_date"] = now_date_str
            self._manifest["last_owned_tiles"] = owned_tiles
            self._manifest["camera_box"] = camera_box
            self._manifest["frames"].append({
                "file": frame_path.name,
                "traffic_file": traffic_frame_path.name if traffic_saved else None,
                "date": now_date_str,
                "population": pop,
                "traffic_flow_pct": traffic_flow_pct,
                "money": format_money(int(stats.get("money_cents") or 0)),
                "milestone": milestone,
            })

            # Capture straight-down 1024x1024 frames for every owned tile for per-tile + stitched mosaic evolution
            should_capture_tiles = force or bool(milestone) or not self._manifest.get("last_tile_evo_date")
            if not should_capture_tiles:
                prev_tile_date = parse_game_date(self._manifest.get("last_tile_evo_date") or "")
                curr_tile_date = parse_game_date(now_date_str)
                tile_count_changed = self._manifest.get("last_tile_evo_owned") != owned_tiles
                if tile_count_changed or not prev_tile_date or not curr_tile_date:
                    should_capture_tiles = True
                elif (curr_tile_date - prev_tile_date).total_seconds() / 86400.0 >= TILE_EVO_MIN_DAYS:
                    should_capture_tiles = True

            if should_capture_tiles:
                try:
                    owned = owned_tiles_list(host=self.host, port=self.port)
                    epochs = self._manifest.setdefault("tile_epochs", [])
                    epoch_idx = len(epochs)
                    short_date = now_date_str.split(" ")[0] if now_date_str else ""
                    captured_tiles: list[list[int]] = []
                    for col, row in owned:
                        tdir = self.tile_frames_dir / f"tile_{col}_{row}"
                        tdir.mkdir(parents=True, exist_ok=True)
                        tfile = tdir / f"frame_{epoch_idx:04d}.jpg"
                        tcx, tcz = tile_centre(col, row)
                        send_mod(
                            "cinema_shot",
                            f"{tcx:.1f}", f"{tcz:.1f}", f"{TILE_SIZE_METRES:.1f}",
                            f"{MOSAIC_ROTATION:.1f}", f"{MOSAIC_TILT:.1f}",
                            TILE_EVO_PX, TILE_EVO_PX,
                            str(tfile), TILE_EVO_JPG_QUALITY, "plain",
                            host=self.host, port=self.port, timeout=35,
                        )
                        if tfile.is_file():
                            captured_tiles.append([col, row])
                    if captured_tiles:
                        epochs.append({
                            "index": epoch_idx,
                            "date": short_date,
                            "population": pop,
                            "cashflow_cents": int(stats.get("cash_delta_cents") or 0),
                            "milestone": milestone,
                            "tiles": captured_tiles,
                        })
                        self._manifest["last_tile_evo_date"] = now_date_str
                        self._manifest["last_tile_evo_owned"] = owned_tiles
                except (CinemaError, OSError):
                    pass

            self._save_manifest()
            return frame_path

    def on_advance_time_reply(self, answer: dict, *, traffic_flow_pct: int | None = None) -> None:
        milestones = answer.get("milestones") or []
        milestone_name = milestones[-1].split(FIELD_SEPARATOR)[0] if milestones else None
        self.capture(force=bool(milestone_name), milestone=milestone_name, traffic_flow_pct=traffic_flow_pct)


def ensure_ffmpeg() -> str:
    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg:
        raise CinemaError("ffmpeg is not installed (install with: brew install ffmpeg)")
    return ffmpeg


def _build_timelapse_video(
    frames_dir: Path,
    out_mp4: Path,
    *,
    target_seconds: float = 10.0,
    hold_final_seconds: float = 1.5,
) -> Path | None:
    if not frames_dir.is_dir():
        return None
    frames = sorted(frames_dir.glob("frame_*.jpg"))
    if len(frames) < 2:
        return None

    ffmpeg = ensure_ffmpeg()
    input_fps = max(1.2, min(20.0, len(frames) / max(3.0, target_seconds)))
    tmp_mp4 = out_mp4.parent / f".{out_mp4.name}.tmp.mp4"
    vf = (
        f"fps=30,"
        f"tpad=stop_mode=clone:stop_duration={hold_final_seconds:.1f},"
        f"format=yuv420p"
    )
    cmd = [
        ffmpeg, "-y",
        "-framerate", f"{input_fps:.3f}",
        "-pattern_type", "glob",
        "-i", str(frames_dir / "frame_*.jpg"),
        "-vf", vf,
        "-c:v", "libx264", "-preset", "medium", "-crf", "22",
        "-movflags", "+faststart",
        str(tmp_mp4),
    ]
    result = subprocess.run(cmd, capture_output=True, text=True)
    if result.returncode != 0:
        tmp_mp4.unlink(missing_ok=True)
        raise CinemaError(f"ffmpeg failed encoding {out_mp4.name}: {result.stderr[-400:]}")
    tmp_mp4.replace(out_mp4)
    return out_mp4


def build_evolution_video(
    run_logs: Path,
    *,
    target_seconds: float = 10.0,
    hold_final_seconds: float = 1.5,
) -> Path | None:
    return _build_timelapse_video(
        run_logs / "evolution",
        run_logs / "evolution.mp4",
        target_seconds=target_seconds,
        hold_final_seconds=hold_final_seconds,
    )


def build_traffic_evolution_video(
    run_logs: Path,
    *,
    target_seconds: float = 10.0,
    hold_final_seconds: float = 1.5,
) -> Path | None:
    return _build_timelapse_video(
        run_logs / "evolution-traffic",
        run_logs / "traffic-evolution.mp4",
        target_seconds=target_seconds,
        hold_final_seconds=hold_final_seconds,
    )


def report_card_camera_view(bounds: dict) -> tuple[float, float, float]:
    """Frame tightly on actual built city footprint for high-detail top-down report-card plates."""
    if int(bounds.get("built_count") or 0) > 0:
        pad = 220.0
        min_x = float(bounds["built_min_x"]) - pad
        max_x = float(bounds["built_max_x"]) + pad
        min_z = float(bounds["built_min_z"]) - pad
        max_z = float(bounds["built_max_z"]) + pad
        cx = (min_x + max_x) * 0.5
        cz = (min_z + max_z) * 0.5
        span_x = max_x - min_x
        span_z = max_z - min_z
        # Unity camera.fieldOfView is vertical FOV, so view.Width controls vertical world span;
        # horizontal span is view.Width * aspect.
        aspect = PLATE_WIDTH_PX / PLATE_HEIGHT_PX
        width = max(span_z, span_x / aspect, 680.0)
        return cx, cz, width
    cx = (float(bounds["owned_min_x"]) + float(bounds["owned_max_x"])) * 0.5
    cz = (float(bounds["owned_min_z"]) + float(bounds["owned_max_z"])) * 0.5
    return cx, cz, 1920.0


def _plate_pill_label(filename: str, title: str, snap: dict) -> str:
    date_str = (snap.get("game_date") or "").split(" ")[0]
    pop = int(snap.get("population") or 0)
    if filename == "traffic.jpg":
        detail = f"{int(snap.get('traffic_flow_pct') or 0)}% Flow"
    elif filename == "pollution.jpg":
        gp = int(snap.get("ground_pollution_pct") or 0)
        dwp = int(snap.get("drinking_water_pollution_pct") if snap.get("drinking_water_pollution_pct") is not None else (snap.get("water_pollution_pct") or 0))
        st = snap.get("sewage_treatment_pct")
        if st is not None:
            detail = f"Ground {gp}% · Sewage {int(st)}% Treated" + (f" · Drink Water {dwp}%" if dwp > 0 else "")
        else:
            detail = f"Ground {gp}% · Drink Water {dwp}%"
    elif filename == "noise.jpg":
        detail = f"Avg {int(snap.get('noise_pollution_pct') or 0)}%"
    elif filename == "land_value.jpg":
        detail = f"Avg ₡{int(snap.get('land_value_avg') or 0)}/m²"
    elif filename == "transport.jpg":
        detail = f"{int(snap.get('transit_riders_total') or 0):,} riders/wk · {int(snap.get('transit_lines_total') or 0)} lines"
    elif filename == "districts.jpg":
        detail = f"{int(snap.get('districts_count') or 0)} districts"
    else:
        detail = f"Pop {pop:,}"
    if filename == "overhead.jpg":
        return f"{title}   ·   {date_str}   ·   {detail}"
    return f"{title}   ·   {detail}   ·   {date_str}   ·   Pop {pop:,}"


def capture_report_card_plates(
    run_logs: Path,
    *,
    host: str = DEFAULT_MOD_HOST,
    port: int = DEFAULT_MOD_PORT,
) -> list[Path]:
    """Capture standardized top-down visual report card plates into runs/<run_id>/snapshots/."""
    bounds = send_mod("city_bounds", host=host, port=port, timeout=15)
    snap = send_mod("telemetry", "report_card", host=host, port=port, timeout=20)
    cx, cz, width = report_card_camera_view(bounds)

    snapshots_dir = run_logs.resolve() / "snapshots"
    snapshots_dir.mkdir(parents=True, exist_ok=True)
    saved: list[Path] = []
    manifest_plates: list[dict] = []

    for filename, overlay, title in REPORT_CARD_PLATES:
        out_path = snapshots_dir / filename
        try:
            send_mod(
                "cinema_shot",
                f"{cx:.1f}", f"{cz:.1f}", f"{width:.1f}", f"{TRAFFIC_ROTATION:.1f}", f"{TRAFFIC_TILT:.1f}",
                PLATE_WIDTH_PX, PLATE_HEIGHT_PX,
                str(out_path), PLATE_JPG_QUALITY, overlay,
                host=host, port=port, timeout=40,
            )
            if out_path.is_file():
                stamp_hud_pill(out_path, _plate_pill_label(filename, title, snap), quality=PLATE_JPG_QUALITY)
                saved.append(out_path)
                manifest_plates.append({
                    "file": filename,
                    "overlay": overlay,
                    "title": title,
                    "caption": _plate_pill_label(filename, title, snap),
                })
        except (CinemaError, OSError):
            continue

    manifest = {
        "captured_at": datetime.now().astimezone().isoformat(timespec="seconds"),
        "game_date": snap.get("game_date") or "",
        "population": int(snap.get("population") or 0),
        "camera": {"cx": round(cx, 1), "cz": round(cz, 1), "width": round(width, 1), "tilt": TRAFFIC_TILT},
        "plates": manifest_plates,
    }
    (snapshots_dir / "manifest.json").write_text(json.dumps(manifest, indent=2))
    return saved


def auto_walkthrough_waypoints(bounds: dict) -> list[tuple[float, float, float, float, float, float]]:
    built_count = int(bounds.get("built_count") or 0)
    if built_count < 3:
        cx = (bounds["owned_min_x"] + bounds["owned_max_x"]) * 0.5
        cz = (bounds["owned_min_z"] + bounds["owned_max_z"]) * 0.5
        return [
            (0.00, cx, cz, 1850.0, 25.0, 48.0),
            (0.35, cx, cz, 900.0, 75.0, 34.0),
            (0.70, cx, cz, 950.0, 145.0, 32.0),
            (1.00, cx, cz, 1900.0, 205.0, 46.0),
        ]

    bx = float(bounds["built_cx"])
    bz = float(bounds["built_cz"])
    span = max(
        float(bounds["built_max_x"]) - float(bounds["built_min_x"]),
        float(bounds["built_max_z"]) - float(bounds["built_min_z"]),
        550.0,
    )
    wide = max(950.0, min(2500.0, span * 1.15))

    core_x, core_z = float(bounds["core_x"]), float(bounds["core_z"])

    # Pick mid-tour close-up highlight: bridge > painted district > tight core pass
    if bounds.get("has_bridge"):
        hi_x, hi_z, hi_w, hi_tilt = float(bounds["bridge_x"]), float(bounds["bridge_z"]), 380.0, 24.0
    elif bounds.get("has_district"):
        hi_x, hi_z, hi_w, hi_tilt = float(bounds["district_x"]), float(bounds["district_z"]), 460.0, 28.0
    else:
        hi_x, hi_z, hi_w, hi_tilt = core_x, core_z, 380.0, 25.0

    # Pick secondary neighborhood sweep: distinct secondary cluster > painted district > overview sweep
    if bounds.get("has_secondary"):
        sec_x, sec_z, sec_w = float(bounds["secondary_x"]), float(bounds["secondary_z"]), 560.0
    elif bounds.get("has_district"):
        sec_x, sec_z, sec_w = float(bounds["district_x"]), float(bounds["district_z"]), 540.0
    else:
        sec_x, sec_z, sec_w = bx, bz, max(620.0, wide * 0.55)

    return [
        (0.00, bx, bz, wide, 28.0, 48.0),
        (0.26, core_x, core_z, 520.0, 65.0, 31.0),
        (0.52, hi_x, hi_z, hi_w, 118.0, hi_tilt),
        (0.76, sec_x, sec_z, sec_w, 168.0, 33.0),
        (1.00, bx, bz, wide * 1.05, 210.0, 45.0),
    ]


def format_waypoints(waypoints: list[tuple[float, float, float, float, float, float]]) -> str:
    return ";".join(
        f"{t:.4f},{x:.1f},{z:.1f},{w:.1f},{rot:.1f},{tilt:.1f}"
        for t, x, z, w, rot, tilt in waypoints
    )


def record_walkthrough(
    out_mp4: Path,
    *,
    duration: float = WALKTHROUGH_DURATION_SECONDS,
    fps: int = WALKTHROUGH_FPS,
    live: bool = True,
    width_px: int = WALKTHROUGH_WIDTH_PX,
    height_px: int = WALKTHROUGH_HEIGHT_PX,
    host: str = DEFAULT_MOD_HOST,
    port: int = DEFAULT_MOD_PORT,
) -> Path:
    ffmpeg = ensure_ffmpeg()
    bounds = send_mod("city_bounds", host=host, port=port, timeout=15)
    waypoints = auto_walkthrough_waypoints(bounds)
    spec = format_waypoints(waypoints)

    out_mp4.parent.mkdir(parents=True, exist_ok=True)
    tmp_mp4 = out_mp4.parent / f".{out_mp4.name}.tmp.mp4"
    with tempfile.TemporaryDirectory(prefix="csai-tour-") as frames_dir:
        send_mod(
            "cinema_tour",
            frames_dir,
            width_px,
            height_px,
            fps,
            f"{duration:.2f}",
            "live" if live else "paused",
            spec,
            host=host,
            port=port,
            timeout=None,
        )
        cmd = [
            ffmpeg, "-y",
            "-framerate", str(fps),
            "-i", str(Path(frames_dir) / "frame_%05d.jpg"),
            "-c:v", "libx264", "-preset", "slow", "-crf", "18",
            "-pix_fmt", "yuv420p",
            "-movflags", "+faststart",
            str(tmp_mp4),
        ]
        result = subprocess.run(cmd, capture_output=True, text=True)
        if result.returncode != 0:
            tmp_mp4.unlink(missing_ok=True)
            raise CinemaError(f"ffmpeg failed encoding walkthrough: {result.stderr[-400:]}")
    tmp_mp4.replace(out_mp4)
    return out_mp4


def owned_tiles_list(
    *,
    host: str = DEFAULT_MOD_HOST,
    port: int = DEFAULT_MOD_PORT,
) -> list[tuple[int, int]]:
    """Return owned tile (col, row) coordinates in 0..4 grid order."""
    ans = send_mod("map_tiles", host=host, port=port, timeout=15)
    states = ans.get("tiles") or ans.get("states") or []
    owned: list[tuple[int, int]] = []
    for idx, state in enumerate(states):
        if str(state).lower() == "owned":
            row, col = divmod(idx, TILES_PER_SIDE)
            owned.append((col, row))
    if not owned:
        owned.append((2, 2))
    return owned


def tile_centre(col: int, row: int) -> tuple[float, float]:
    return (col - 2) * TILE_SIZE_METRES, (row - 2) * TILE_SIZE_METRES


def tile_district_labels(
    *,
    host: str = DEFAULT_MOD_HOST,
    port: int = DEFAULT_MOD_PORT,
) -> dict[tuple[int, int], list[str]]:
    """Map each tile (col, row) to named districts inside it, sorted by population descending."""
    by_tile: dict[tuple[int, int], list[tuple[int, str]]] = {}
    try:
        ans = send_mod("districts", host=host, port=port, timeout=15)
    except CinemaError:
        return {}
    for raw in ans.get("districts") or []:
        parts = str(raw).split(FIELD_SEPARATOR)
        if len(parts) < 6:
            continue
        name = parts[1].strip()
        if not name:
            continue
        try:
            cx = float(parts[3])
            cz = float(parts[4])
            pop = int(float(parts[5]))
        except ValueError:
            continue
        col = int((cx + 4800.0) // TILE_SIZE_METRES)
        row = int((cz + 4800.0) // TILE_SIZE_METRES)
        if 0 <= col < TILES_PER_SIDE and 0 <= row < TILES_PER_SIDE:
            by_tile.setdefault((col, row), []).append((pop, name))
    out: dict[tuple[int, int], list[str]] = {}
    for key, entries in by_tile.items():
        entries.sort(key=lambda item: (-item[0], item[1]))
        out[key] = [name for _, name in entries]
    return out


def stamp_caption_pill_bottom_left(
    image_path: Path,
    label: str,
    *,
    quality: int = 92,
) -> None:
    with Image.open(image_path) as im:
        rgba = im.convert("RGBA")
        w, h = rgba.size
        overlay = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        draw = ImageDraw.Draw(overlay)
        font = load_hud_font(24)
        pad_x, pad_y = 18, 11
        margin = 28
        bbox = draw.textbbox((0, 0), label, font=font)
        tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
        box_w = tw + pad_x * 2
        box_h = th + pad_y * 2
        x0 = margin
        y0 = h - margin - box_h
        draw.rounded_rectangle([x0, y0, x0 + box_w, y0 + box_h], radius=12, fill=(14, 18, 24, 205))
        draw.text((x0 + pad_x - bbox[0], y0 + pad_y - bbox[1]), label, font=font, fill=(242, 244, 248, 255))
        combined = Image.alpha_composite(rgba, overlay).convert("RGB")
        combined.save(image_path, quality=quality)


def capture_tile_mosaic(
    out_path: Path,
    *,
    overlay: str = "plain",
    tile_px: int = MOSAIC_TILE_PX,
    owned_only: bool = False,
    stamp_hud: bool = True,
    host: str = DEFAULT_MOD_HOST,
    port: int = DEFAULT_MOD_PORT,
) -> Path:
    """Shoot each tile straight down (90 deg, 1920 m footprint) and stitch into one crisp mosaic."""
    owned = owned_tiles_list(host=host, port=port)
    owned_set = set(owned)
    min_col = min(c for c, _ in owned)
    max_col = max(c for c, _ in owned)
    min_row = min(r for _, r in owned)
    max_row = max(r for _, r in owned)
    cols = max_col - min_col + 1
    rows = max_row - min_row + 1

    canvas = Image.new("RGB", (cols * tile_px, rows * tile_px), (18, 22, 28))
    with tempfile.TemporaryDirectory(prefix="csai-mosaic-") as tmp_dir:
        tmp_root = Path(tmp_dir)
        for row in range(min_row, max_row + 1):
            for col in range(min_col, max_col + 1):
                if owned_only and (col, row) not in owned_set:
                    continue
                cx, cz = tile_centre(col, row)
                tile_file = tmp_root / f"tile_{col}_{row}.jpg"
                send_mod(
                    "cinema_shot",
                    f"{cx:.1f}", f"{cz:.1f}", f"{TILE_SIZE_METRES:.1f}",
                    f"{MOSAIC_ROTATION:.1f}", f"{MOSAIC_TILT:.1f}",
                    tile_px, tile_px,
                    str(tile_file), MOSAIC_JPG_QUALITY, overlay,
                    host=host, port=port, timeout=45,
                )
                if tile_file.is_file():
                    with Image.open(tile_file) as tile_im:
                        if tile_im.size != (tile_px, tile_px):
                            tile_im = tile_im.resize((tile_px, tile_px), Image.Resampling.LANCZOS)
                        paste_x = (col - min_col) * tile_px
                        # Higher row (+z) is visually UP in straight-down rotation=0 renders.
                        paste_y = (max_row - row) * tile_px
                        canvas.paste(tile_im, (paste_x, paste_y))

    out_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_out = out_path.parent / f".{out_path.name}.tmp{out_path.suffix or '.jpg'}"
    if out_path.suffix.lower() == ".png":
        canvas.save(tmp_out, format="PNG")
    else:
        canvas.save(tmp_out, format="JPEG", quality=MOSAIC_JPG_QUALITY)
    tmp_out.replace(out_path)

    if stamp_hud:
        try:
            snap = send_mod("telemetry", "mosaic", host=host, port=port, timeout=20)
            date_str = str(snap.get("game_date") or "").split(" ")[0]
            pop = int(snap.get("population") or 0)
            title = "Satellite Mosaic" if overlay == "plain" else f"Mosaic ({overlay.replace('_', ' ').title()})"
            label = f"{title}   ·   {date_str}   ·   Pop {pop:,}   ·   {len(owned)} Tiles ({cols}×{rows})"
            stamp_hud_pill(out_path, label, quality=MOSAIC_JPG_QUALITY)
        except (CinemaError, OSError):
            pass

    return out_path


def _encode_clip(frames_dir: Path, out_mp4: Path, fps: int, ffmpeg: str) -> None:
    cmd = [
        ffmpeg, "-y",
        "-framerate", str(fps),
        "-i", str(frames_dir / "frame_%05d.jpg"),
        "-c:v", "libx264", "-preset", "slow", "-crf", "18",
        "-pix_fmt", "yuv420p",
        "-movflags", "+faststart",
        str(out_mp4),
    ]
    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode != 0:
        raise CinemaError(f"ffmpeg failed encoding tile clip: {res.stderr[-400:]}")


def _concat_clips_xfade(
    clips: list[tuple[Path, float]],
    out_mp4: Path,
    *,
    xfade_seconds: float,
    ffmpeg: str,
) -> None:
    if len(clips) == 1:
        shutil.copy2(clips[0][0], out_mp4)
        return
    inputs: list[str] = []
    for clip_path, _ in clips:
        inputs.extend(["-i", str(clip_path)])
    filters: list[str] = []
    prev_label = "[0:v]"
    accumulated = clips[0][1]
    for i in range(1, len(clips)):
        offset = max(0.1, accumulated - xfade_seconds)
        next_label = f"[v{i}]" if i < len(clips) - 1 else "[vout]"
        filters.append(
            f"{prev_label}[{i}:v]xfade=transition=fade:duration={xfade_seconds:.2f}:offset={offset:.3f}{next_label}"
        )
        prev_label = next_label
        accumulated = offset + clips[i][1]
    cmd = [
        ffmpeg, "-y",
        *inputs,
        "-filter_complex", ";".join(filters),
        "-map", "[vout]",
        "-c:v", "libx264", "-preset", "slow", "-crf", "18",
        "-pix_fmt", "yuv420p",
        "-movflags", "+faststart",
        str(out_mp4),
    ]
    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode != 0:
        raise CinemaError(f"ffmpeg failed stitching tile walkthrough: {res.stderr[-400:]}")


def record_tile_walkthrough(
    out_mp4: Path,
    *,
    clip_seconds: float = TILE_TOUR_CLIP_SECONDS,
    hero_seconds: float = TILE_TOUR_HERO_SECONDS,
    xfade_seconds: float = TILE_TOUR_XFADE_SECONDS,
    fps: int = WALKTHROUGH_FPS,
    live: bool = True,
    width_px: int = WALKTHROUGH_WIDTH_PX,
    height_px: int = WALKTHROUGH_HEIGHT_PX,
    host: str = DEFAULT_MOD_HOST,
    port: int = DEFAULT_MOD_PORT,
) -> Path:
    """Film a close-up 3D glide over each owned tile, crossfaded with a final wide hero pull-back."""
    ffmpeg = ensure_ffmpeg()
    owned = owned_tiles_list(host=host, port=port)
    # Geographic sweep: south-to-north (row ascending), west-to-east (col ascending)
    owned.sort(key=lambda t: (t[1], t[0]))
    districts_by_tile = tile_district_labels(host=host, port=port)
    bounds = send_mod("city_bounds", host=host, port=port, timeout=15)
    snap = send_mod("telemetry", "tile_tour", host=host, port=port, timeout=20)
    city_pop = int(snap.get("population") or 0)
    date_str = str(snap.get("game_date") or "").split(" ")[0]

    out_mp4.parent.mkdir(parents=True, exist_ok=True)
    tmp_mp4 = out_mp4.parent / f".{out_mp4.name}.tmp.mp4"
    clips: list[tuple[Path, float]] = []

    with tempfile.TemporaryDirectory(prefix="csai-tile-tour-") as work_dir:
        work = Path(work_dir)
        for idx, (col, row) in enumerate(owned):
            cx, cz = tile_centre(col, row)
            base_rot = (25.0 + idx * 35.0) % 360.0
            waypoints = [
                (0.00, cx - 180.0, cz - 140.0, 960.0, base_rot, 34.0),
                (0.50, cx, cz, 760.0, base_rot + 22.0, 28.0),
                (1.00, cx + 180.0, cz + 140.0, 880.0, base_rot + 42.0, 31.0),
            ]
            frames_dir = work / f"frames_tile_{idx:02d}"
            frames_dir.mkdir(parents=True, exist_ok=True)
            send_mod(
                "cinema_tour",
                str(frames_dir),
                width_px,
                height_px,
                fps,
                f"{clip_seconds:.2f}",
                "live" if live else "paused",
                format_waypoints(waypoints),
                host=host,
                port=port,
                timeout=None,
            )
            names = districts_by_tile.get((col, row)) or []
            if names:
                caption = " · ".join(names[:3])
            else:
                caption = f"Tile ({col - 2:+d}, {row - 2:+d})"
            for frame_file in sorted(frames_dir.glob("frame_*.jpg")):
                stamp_caption_pill_bottom_left(frame_file, caption)
            clip_mp4 = work / f"clip_{idx:02d}.mp4"
            _encode_clip(frames_dir, clip_mp4, fps, ffmpeg)
            clips.append((clip_mp4, clip_seconds))

        # Final wide hero pull-back over the whole built metropolis
        bx = float(bounds.get("built_cx") or 0.0)
        bz = float(bounds.get("built_cz") or 0.0)
        span = max(
            float(bounds.get("built_max_x", 960.0)) - float(bounds.get("built_min_x", -960.0)),
            float(bounds.get("built_max_z", 960.0)) - float(bounds.get("built_min_z", -960.0)),
            1920.0,
        )
        wide = min(4600.0, max(1600.0, span * 0.92))
        hero_waypoints = [
            (0.00, bx, bz, wide * 0.62, 22.0, 34.0),
            (1.00, bx, bz, wide, 58.0, 44.0),
        ]
        hero_frames = work / "frames_hero"
        hero_frames.mkdir(parents=True, exist_ok=True)
        send_mod(
            "cinema_tour",
            str(hero_frames),
            width_px,
            height_px,
            fps,
            f"{hero_seconds:.2f}",
            "live" if live else "paused",
            format_waypoints(hero_waypoints),
            host=host,
            port=port,
            timeout=None,
        )
        hero_caption = f"Full Metropolis · Pop {city_pop:,} · {len(owned)} Tiles · {date_str}"
        for frame_file in sorted(hero_frames.glob("frame_*.jpg")):
            stamp_caption_pill_bottom_left(frame_file, hero_caption)
        hero_mp4 = work / "clip_hero.mp4"
        _encode_clip(hero_frames, hero_mp4, fps, ffmpeg)
        clips.append((hero_mp4, hero_seconds))

        _concat_clips_xfade(clips, tmp_mp4, xfade_seconds=xfade_seconds, ffmpeg=ffmpeg)

    tmp_mp4.replace(out_mp4)
    return out_mp4


def build_tile_evolution_videos(
    run_logs: Path,
    *,
    target_seconds: float = 10.0,
    host: str = DEFAULT_MOD_HOST,
    port: int = DEFAULT_MOD_PORT,
) -> list[Path]:
    """Encode one 1024x1024 timelapse MP4 per owned tile into runs/<run>/tile-evolution/."""
    run_dir = run_logs.resolve()
    tile_root = run_dir / "evolution-tiles"
    manifest_path = run_dir / "evolution" / "manifest.json"
    if not tile_root.is_dir():
        return []

    ffmpeg = ensure_ffmpeg()
    epoch_by_idx: dict[int, dict] = {}
    if manifest_path.is_file():
        try:
            m = json.loads(manifest_path.read_text())
            for ep in m.get("tile_epochs") or []:
                epoch_by_idx[int(ep["index"])] = ep
        except (json.JSONDecodeError, KeyError, ValueError):
            pass

    districts_by_tile: dict[tuple[int, int], list[str]] = {}
    try:
        districts_by_tile = tile_district_labels(host=host, port=port)
    except CinemaError:
        pass

    out_dir = run_dir / "tile-evolution"
    out_dir.mkdir(parents=True, exist_ok=True)
    built: list[Path] = []
    manifest_items: list[dict] = []

    tile_dirs = sorted(p for p in tile_root.iterdir() if p.is_dir() and p.name.startswith("tile_"))
    for tdir in tile_dirs:
        parts = tdir.name.split("_")
        if len(parts) != 3:
            continue
        try:
            col, row = int(parts[1]), int(parts[2])
        except ValueError:
            continue
        frames = sorted(tdir.glob("frame_*.jpg"))
        if len(frames) < 2:
            continue

        names = districts_by_tile.get((col, row)) or []
        coord_label = f"Tile ({col - 2:+d}, {row - 2:+d})"
        title = f"{coord_label} · {' · '.join(names[:2])}" if names else coord_label

        fps = max(1.0, min(12.0, len(frames) / max(3.0, target_seconds)))
        out_mp4 = out_dir / f"{tdir.name}.mp4"
        tmp_mp4 = out_dir / f".{tdir.name}.tmp.mp4"

        with tempfile.TemporaryDirectory(prefix="csai-tile-evo-") as stage:
            stage_dir = Path(stage)
            for seq, src in enumerate(frames):
                dst = stage_dir / f"frame_{seq:05d}.jpg"
                shutil.copy2(src, dst)
                try:
                    ep_idx = int(src.stem.split("_")[1])
                except (IndexError, ValueError):
                    ep_idx = -1
                ep = epoch_by_idx.get(ep_idx) or {}
                dstr = ep.get("date") or ""
                pop = ep.get("population")
                pill_parts = [title]
                if dstr:
                    pill_parts.append(str(dstr))
                if pop is not None:
                    pill_parts.append(f"Pop {int(pop):,}")
                try:
                    stamp_hud_pill(dst, "   ·   ".join(pill_parts), milestone=ep.get("milestone"), quality=TILE_EVO_JPG_QUALITY)
                except OSError:
                    pass
            cmd = [
                ffmpeg, "-y",
                "-framerate", f"{fps:.3f}",
                "-i", str(stage_dir / "frame_%05d.jpg"),
                "-c:v", "libx264", "-preset", "slow", "-crf", "19",
                "-pix_fmt", "yuv420p",
                "-movflags", "+faststart",
                str(tmp_mp4),
            ]
            res = subprocess.run(cmd, capture_output=True, text=True)
            if res.returncode != 0:
                tmp_mp4.unlink(missing_ok=True)
                continue
        tmp_mp4.replace(out_mp4)
        built.append(out_mp4)
        manifest_items.append({
            "file": out_mp4.name,
            "col": col,
            "row": row,
            "title": title,
            "frames": len(frames),
        })

    if manifest_items:
        manifest_items.sort(key=lambda item: (item["row"], item["col"]))
        (out_dir / "manifest.json").write_text(json.dumps({"tiles": manifest_items}, indent=2))
    return built


def build_mosaic_evolution_video(
    run_logs: Path,
    *,
    target_seconds: float = 12.0,
    max_dim: int = 2048,
) -> Path | None:
    """Stitch per-tile evolution frames at each epoch into one crisp top-down satellite timelapse."""
    run_dir = run_logs.resolve()
    tile_root = run_dir / "evolution-tiles"
    manifest_path = run_dir / "evolution" / "manifest.json"
    if not tile_root.is_dir() or not manifest_path.is_file():
        return None
    try:
        manifest = json.loads(manifest_path.read_text())
    except json.JSONDecodeError:
        return None
    epochs = manifest.get("tile_epochs") or []
    if len(epochs) < 2:
        return None

    all_tiles: set[tuple[int, int]] = set()
    for ep in epochs:
        for pair in ep.get("tiles") or []:
            all_tiles.add((int(pair[0]), int(pair[1])))
    if not all_tiles:
        return None

    min_col = min(c for c, _ in all_tiles)
    max_col = max(c for c, _ in all_tiles)
    min_row = min(r for _, r in all_tiles)
    max_row = max(r for _, r in all_tiles)
    cols = max_col - min_col + 1
    rows = max_row - min_row + 1
    cell_px = min(TILE_EVO_PX, max(256, (max_dim // max(cols, rows)) // 2 * 2))
    out_w = cols * cell_px
    out_h = rows * cell_px

    ffmpeg = ensure_ffmpeg()
    out_mp4 = run_dir / "evolution-mosaic.mp4"
    tmp_mp4 = run_dir / ".evolution-mosaic.tmp.mp4"

    with tempfile.TemporaryDirectory(prefix="csai-mosaic-evo-") as stage:
        stage_dir = Path(stage)
        last_seen: dict[tuple[int, int], Path] = {}
        written = 0
        for ep in epochs:
            ep_idx = int(ep["index"])
            canvas = Image.new("RGB", (out_w, out_h), (18, 22, 28))
            for col, row in all_tiles:
                cand = tile_root / f"tile_{col}_{row}" / f"frame_{ep_idx:04d}.jpg"
                if cand.is_file():
                    last_seen[(col, row)] = cand
                src = last_seen.get((col, row))
                if src and src.is_file():
                    with Image.open(src) as im:
                        if im.size != (cell_px, cell_px):
                            im = im.resize((cell_px, cell_px), Image.Resampling.LANCZOS)
                        canvas.paste(im, ((col - min_col) * cell_px, (max_row - row) * cell_px))
            frame_file = stage_dir / f"frame_{written:05d}.jpg"
            canvas.save(frame_file, format="JPEG", quality=TILE_EVO_JPG_QUALITY)
            dstr = ep.get("date") or ""
            pop = int(ep.get("population") or 0)
            cf = int(ep.get("cashflow_cents") or 0)
            label = f"Stitched Satellite   ·   {dstr}   ·   Pop {pop:,}   ·   {format_signed_cashflow(cf)}"
            try:
                stamp_hud_pill(frame_file, label, milestone=ep.get("milestone"), quality=TILE_EVO_JPG_QUALITY)
            except OSError:
                pass
            written += 1

        if written < 2:
            return None
        fps = max(1.0, min(12.0, written / max(4.0, target_seconds)))
        cmd = [
            ffmpeg, "-y",
            "-framerate", f"{fps:.3f}",
            "-i", str(stage_dir / "frame_%05d.jpg"),
            "-c:v", "libx264", "-preset", "slow", "-crf", "19",
            "-pix_fmt", "yuv420p",
            "-movflags", "+faststart",
            str(tmp_mp4),
        ]
        res = subprocess.run(cmd, capture_output=True, text=True)
        if res.returncode != 0:
            tmp_mp4.unlink(missing_ok=True)
            raise CinemaError(f"ffmpeg failed encoding mosaic evolution: {res.stderr[-400:]}")
    tmp_mp4.replace(out_mp4)
    return out_mp4


def resolve_run_dir(run_ref: str) -> Path:
    candidate = Path(run_ref)
    if candidate.is_dir():
        return candidate.resolve()
    by_id = RUNS / run_ref
    if by_id.is_dir():
        return by_id
    raise CinemaError(f"Run folder not found: {run_ref}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Capture neutral city evolution timelapses and 3D walkthrough videos.")
    sub = parser.add_subparsers(dest="command", required=True)

    walk = sub.add_parser("walkthrough", help="film a smooth multi-zoom 3D walkthrough MP4 of the currently loaded city")
    walk.add_argument("--out", type=Path, required=True, help="output MP4 path")
    walk.add_argument("--duration", type=float, default=WALKTHROUGH_DURATION_SECONDS, help="video length in seconds (default 14)")
    walk.add_argument("--fps", type=int, default=WALKTHROUGH_FPS, help="frames per second (default 30)")
    walk.add_argument("--paused", action="store_true", help="keep the city paused instead of filming live 1x traffic")
    walk.add_argument("--width", type=int, default=WALKTHROUGH_WIDTH_PX, help="video width in pixels (default 1920)")
    walk.add_argument("--height", type=int, default=WALKTHROUGH_HEIGHT_PX, help="video height in pixels (default 1080)")

    shot = sub.add_parser("shot", help="take one neutral 16:9 3D isometric snapshot of the loaded city")
    shot.add_argument("--out", type=Path, required=True, help="output JPG or PNG path")
    shot.add_argument("--width", type=int, default=EVOLUTION_WIDTH_PX)
    shot.add_argument("--height", type=int, default=EVOLUTION_HEIGHT_PX)

    evo = sub.add_parser("evolution", help="stitch runs/<RUN>/evolution/ frames into evolution.mp4")
    evo.add_argument("--run", required=True, help="run ID or path")
    evo.add_argument("--seconds", type=float, default=10.0, help="target timelapse duration in seconds")

    tevo = sub.add_parser("traffic-evolution", help="stitch runs/<RUN>/evolution-traffic/ frames into traffic-evolution.mp4")
    tevo.add_argument("--run", required=True, help="run ID or path")
    tevo.add_argument("--seconds", type=float, default=10.0, help="target timelapse duration in seconds")

    tile_evo = sub.add_parser("tile-evolution", help="encode per-tile evolution MP4s and stitched evolution-mosaic.mp4 from evolution-tiles/")
    tile_evo.add_argument("--run", required=True, help="run ID or path")
    tile_evo.add_argument("--seconds", type=float, default=10.0, help="target timelapse duration in seconds")

    plates = sub.add_parser("plates", help="capture standardized top-down visual report card plates into runs/<RUN>/snapshots/")
    plates.add_argument("--run", required=True, help="run ID or path")

    mosaic = sub.add_parser("mosaic", help="capture straight-down tile-by-tile shots and stitch into a high-res satellite mosaic")
    mosaic.add_argument("--out", type=Path, required=True, help="output JPG or PNG path")
    mosaic.add_argument("--overlay", default="plain", help="overlay view (plain, traffic, transport, land_value, pollution, noise_pollution, districts)")
    mosaic.add_argument("--tile-px", type=int, default=MOSAIC_TILE_PX, help=f"square pixel resolution per tile (default {MOSAIC_TILE_PX})")
    mosaic.add_argument("--owned-only", action="store_true", help="leave unowned bounding-box tiles blank instead of shooting surrounding terrain")
    mosaic.add_argument("--no-hud", action="store_true", help="omit the top-left HUD pill")

    ttour = sub.add_parser("tile-tour", help="film a close-up 1080p 3D walkthrough scene per owned tile, crossfaded with a wide hero finale")
    ttour.add_argument("--out", type=Path, required=True, help="output MP4 path")
    ttour.add_argument("--clip-seconds", type=float, default=TILE_TOUR_CLIP_SECONDS, help=f"seconds per tile clip (default {TILE_TOUR_CLIP_SECONDS:g})")
    ttour.add_argument("--hero-seconds", type=float, default=TILE_TOUR_HERO_SECONDS, help=f"seconds for final wide hero pull-back (default {TILE_TOUR_HERO_SECONDS:g})")
    ttour.add_argument("--fps", type=int, default=WALKTHROUGH_FPS, help=f"frames per second (default {WALKTHROUGH_FPS})")
    ttour.add_argument("--paused", action="store_true", help="keep the city paused instead of filming live 1x traffic")
    ttour.add_argument("--width", type=int, default=WALKTHROUGH_WIDTH_PX, help=f"video width in pixels (default {WALKTHROUGH_WIDTH_PX})")
    ttour.add_argument("--height", type=int, default=WALKTHROUGH_HEIGHT_PX, help=f"video height in pixels (default {WALKTHROUGH_HEIGHT_PX})")

    args = parser.parse_args()
    try:
        if args.command == "walkthrough":
            out = record_walkthrough(
                args.out.resolve(),
                duration=args.duration,
                fps=args.fps,
                live=not args.paused,
                width_px=args.width,
                height_px=args.height,
            )
            size_mb = out.stat().st_size / (1024 * 1024)
            print(f"Saved walkthrough video: {out} ({size_mb:.1f} MB)")
        elif args.command == "tile-tour":
            out = record_tile_walkthrough(
                args.out.resolve(),
                clip_seconds=args.clip_seconds,
                hero_seconds=args.hero_seconds,
                fps=args.fps,
                live=not args.paused,
                width_px=args.width,
                height_px=args.height,
            )
            size_mb = out.stat().st_size / (1024 * 1024)
            print(f"Saved tile-by-tile walkthrough video: {out} ({size_mb:.1f} MB)")
        elif args.command == "mosaic":
            out = capture_tile_mosaic(
                args.out.resolve(),
                overlay=args.overlay,
                tile_px=args.tile_px,
                owned_only=args.owned_only,
                stamp_hud=not args.no_hud,
            )
            size_mb = out.stat().st_size / (1024 * 1024)
            print(f"Saved tile-by-tile mosaic: {out} ({size_mb:.1f} MB)")
        elif args.command == "shot":
            bounds = send_mod("city_bounds", timeout=15)
            cx, cz, w, rot, tilt, _ = evolution_camera_view(bounds)
            out = args.out.resolve()
            send_mod("cinema_shot", f"{cx:.1f}", f"{cz:.1f}", f"{w:.1f}", f"{rot:.1f}", f"{tilt:.1f}", args.width, args.height, str(out), EVOLUTION_JPG_QUALITY, timeout=30)
            print(f"Saved neutral shot: {out}")
        elif args.command == "evolution":
            run_dir = resolve_run_dir(args.run)
            out = build_evolution_video(run_dir, target_seconds=args.seconds)
            if out is None:
                print(f"Not enough evolution frames in {run_dir / 'evolution'} to build a timelapse.")
                return 1
            size_mb = out.stat().st_size / (1024 * 1024)
            print(f"Saved evolution timelapse: {out} ({size_mb:.1f} MB)")
        elif args.command == "traffic-evolution":
            run_dir = resolve_run_dir(args.run)
            out = build_traffic_evolution_video(run_dir, target_seconds=args.seconds)
            if out is None:
                print(f"Not enough traffic frames in {run_dir / 'evolution-traffic'} to build a timelapse.")
                return 1
            size_mb = out.stat().st_size / (1024 * 1024)
            print(f"Saved traffic evolution timelapse: {out} ({size_mb:.1f} MB)")
        elif args.command == "tile-evolution":
            run_dir = resolve_run_dir(args.run)
            built = build_tile_evolution_videos(run_dir, target_seconds=args.seconds)
            mosaic_mp4 = build_mosaic_evolution_video(run_dir, target_seconds=max(args.seconds, 12.0))
            print(f"Saved {len(built)} per-tile evolution videos in {run_dir / 'tile-evolution'}")
            if mosaic_mp4 is not None:
                size_mb = mosaic_mp4.stat().st_size / (1024 * 1024)
                print(f"Saved stitched satellite evolution timelapse: {mosaic_mp4} ({size_mb:.1f} MB)")
        elif args.command == "plates":
            run_dir = resolve_run_dir(args.run)
            saved = capture_report_card_plates(run_dir)
            print(f"Saved {len(saved)} report-card plates in {run_dir / 'snapshots'}")
            for p in saved:
                print(f"  {p.name}")
    except CinemaError as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
