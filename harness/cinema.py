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

EVOLUTION_WIDTH_PX = 1280
EVOLUTION_HEIGHT_PX = 720
EVOLUTION_TILT = 46.0
EVOLUTION_ROTATION = 35.0
EVOLUTION_MIN_DAYS = 14.0
EVOLUTION_JPG_QUALITY = 90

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

        draw.rounded_rectangle([x0, y0, x0 + box_w, y0 + box_h], radius=12, fill=(14, 18, 24, 195))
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
        combined.save(image_path, quality=EVOLUTION_JPG_QUALITY)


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
    """Captures clean 16:9 3D isometric city-evolution snapshots outside the agent's workspace."""

    def __init__(self, run_logs: Path, host: str = DEFAULT_MOD_HOST, port: int = DEFAULT_MOD_PORT) -> None:
        self.run_logs = run_logs
        self.frames_dir = run_logs / "evolution"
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
        self.manifest_path.write_text(json.dumps(self._manifest, indent=2))

    def capture(self, *, force: bool = False, milestone: str | None = None) -> Path | None:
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

            self.frames_dir.mkdir(parents=True, exist_ok=True)
            index = len(self._manifest["frames"])
            frame_path = self.frames_dir / f"frame_{index:04d}.jpg"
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

            try:
                stamp_evolution_hud(
                    frame_path,
                    date_str=now_date_str,
                    population=int(stats.get("population") or 0),
                    cashflow_cents=int(stats.get("cash_delta_cents") or 0),
                    milestone=milestone,
                )
            except OSError:
                pass

            self._manifest["last_date"] = now_date_str
            self._manifest["last_owned_tiles"] = owned_tiles
            self._manifest["camera_box"] = camera_box
            self._manifest["frames"].append({
                "file": frame_path.name,
                "date": now_date_str,
                "population": int(stats.get("population") or 0),
                "money": format_money(int(stats.get("money_cents") or 0)),
                "milestone": milestone,
            })
            self._save_manifest()
            return frame_path

    def on_advance_time_reply(self, answer: dict) -> None:
        milestones = answer.get("milestones") or []
        milestone_name = milestones[-1].split(FIELD_SEPARATOR)[0] if milestones else None
        self.capture(force=bool(milestone_name), milestone=milestone_name)


def ensure_ffmpeg() -> str:
    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg:
        raise CinemaError("ffmpeg is not installed (install with: brew install ffmpeg)")
    return ffmpeg


def build_evolution_video(
    run_logs: Path,
    *,
    target_seconds: float = 10.0,
    hold_final_seconds: float = 1.5,
) -> Path | None:
    frames_dir = run_logs / "evolution"
    if not frames_dir.is_dir():
        return None
    frames = sorted(frames_dir.glob("frame_*.jpg"))
    if len(frames) < 2:
        return None

    ffmpeg = ensure_ffmpeg()
    input_fps = max(1.2, min(20.0, len(frames) / max(3.0, target_seconds)))
    out_mp4 = run_logs / "evolution.mp4"
    tmp_mp4 = run_logs / ".evolution.tmp.mp4"
    vf = (
        f"fps=30,"
        f"tpad=stop_mode=clone:stop_duration={hold_final_seconds:.1f},"
        f"format=yuv420p"
    )
    cmd = [
        ffmpeg, "-y",
        "-framerate", f"{input_fps:.3f}",
        "-i", str(frames_dir / "frame_%04d.jpg"),
        "-vf", vf,
        "-c:v", "libx264", "-preset", "medium", "-crf", "24",
        "-movflags", "+faststart",
        str(tmp_mp4),
    ]
    result = subprocess.run(cmd, capture_output=True, text=True)
    if result.returncode != 0:
        tmp_mp4.unlink(missing_ok=True)
        raise CinemaError(f"ffmpeg failed encoding evolution.mp4: {result.stderr[-400:]}")
    tmp_mp4.replace(out_mp4)
    return out_mp4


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
    except CinemaError as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
