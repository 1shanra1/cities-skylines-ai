"""Host-only save/load automation for reproducible Cities: Skylines eval runs.

Never staged into the agent container and blocked at the GameBridge level.
"""

from __future__ import annotations

import argparse
import re
import shutil
import sys
import time
from pathlib import Path

from cinema import CinemaError, send_mod
from csai import DEFAULT_MOD_HOST, DEFAULT_MOD_PORT, FIELD_SEPARATOR


class SaveError(Exception):
    pass


def sanitize_save_slug(text: str) -> str:
    cleaned = re.sub(r"[^A-Za-z0-9._-]+", "-", (text or "").strip()).strip("-.")
    return cleaned[:96] or "eval-city"


def default_run_save_name(run_id: str, model: str | None = None) -> str:
    if model:
        slug = sanitize_save_slug(model)
        return sanitize_save_slug(f"{run_id}-{slug}")
    return sanitize_save_slug(run_id)


def list_saves(*, host: str = DEFAULT_MOD_HOST, port: int = DEFAULT_MOD_PORT) -> tuple[str, list[dict]]:
    try:
        ans = send_mod("list_saves", host=host, port=port, timeout=15.0)
    except CinemaError as exc:
        raise SaveError(str(exc)) from exc
    saves = []
    for raw in ans.get("saves") or []:
        parts = raw.split(FIELD_SEPARATOR)
        saves.append({
            "name": parts[0] if len(parts) > 0 else "",
            "city_name": parts[1] if len(parts) > 1 else "",
            "population": parts[2] if len(parts) > 2 else "",
            "cash": parts[3] if len(parts) > 3 else "",
            "timestamp": parts[4] if len(parts) > 4 else "",
            "path": parts[5] if len(parts) > 5 else "",
        })
    return ans.get("saves_dir") or "", saves


def save_city(
    save_name: str,
    *,
    overwrite: bool = False,
    archive_to: Path | None = None,
    host: str = DEFAULT_MOD_HOST,
    port: int = DEFAULT_MOD_PORT,
) -> dict:
    clean_name = sanitize_save_slug(save_name)
    try:
        ans = send_mod(
            "save_city",
            clean_name,
            "overwrite" if overwrite else "new",
            host=host,
            port=port,
            timeout=120.0,
        )
    except CinemaError as exc:
        raise SaveError(str(exc)) from exc

    saved_path = Path(ans.get("path") or "")
    if archive_to is not None and saved_path.is_file():
        archive_to.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(saved_path, archive_to)
        ans["archive_path"] = str(archive_to)
    return ans


def load_save_and_wait(
    save_name: str,
    *,
    timeout_seconds: float = 180.0,
    host: str = DEFAULT_MOD_HOST,
    port: int = DEFAULT_MOD_PORT,
) -> dict:
    """Trigger LoadingManager.LoadLevel on `save_name` and wait until the bridge returns ready."""
    try:
        ans = send_mod("load_save", save_name, host=host, port=port, timeout=20.0)
    except CinemaError as exc:
        raise SaveError(str(exc)) from exc

    deadline = time.monotonic() + timeout_seconds
    # Phase 1: wait briefly for OnLevelUnloading to stop the old bridge (up to 30s).
    saw_drop = False
    drop_deadline = min(deadline, time.monotonic() + 30.0)
    time.sleep(0.5)
    while time.monotonic() < drop_deadline:
        try:
            send_mod("stats", host=host, port=port, timeout=2.0)
        except CinemaError:
            saw_drop = True
            break
        time.sleep(0.4)

    # Phase 2: wait for OnLevelLoaded -> CsaiSession.StartForNewlyLoadedCity to bring the bridge back.
    if not saw_drop:
        # Even if load was so fast we missed the drop, give Unity a brief moment to settle.
        time.sleep(1.5)

    last_err: str = "timed out waiting for loaded city"
    while time.monotonic() < deadline:
        try:
            stats = send_mod("stats", host=host, port=port, timeout=5.0)
            if stats.get("ok"):
                return {
                    "loaded": ans.get("loading") or save_name,
                    "city_name": ans.get("city_name") or "",
                    "stats": stats,
                }
        except CinemaError as exc:
            last_err = str(exc)
        time.sleep(1.0)
    raise SaveError(f"Timed out waiting for '{save_name}' to finish loading: {last_err}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Host-only save/load automation for Cities: Skylines evals.")
    sub = parser.add_subparsers(dest="command", required=True)

    sub.add_parser("list", help="list available local Cities: Skylines saves")

    save_p = sub.add_parser("save", help="save the currently loaded city as a new local .crp file")
    save_p.add_argument("name", help="save name (without .crp)")
    save_p.add_argument("--overwrite", action="store_true", help="allow overwriting an existing non-benchmark save")
    save_p.add_argument("--archive", type=Path, help="optional path to copy the saved .crp file")

    load_p = sub.add_parser("load", help="load a saved city and wait until the mod bridge is ready")
    load_p.add_argument("name", help="save name (without .crp)")
    load_p.add_argument("--timeout", type=float, default=180.0, help="seconds to wait for load completion")

    args = parser.parse_args()
    try:
        if args.command == "list":
            saves_dir, saves = list_saves()
            print(f"Saves directory: {saves_dir}")
            if not saves:
                print("  (no saves found)")
            for s in saves:
                print(f"  {s['name']}  |  city={s['city_name']}  |  pop={s['population']}  |  {s['timestamp']}")
        elif args.command == "save":
            res = save_city(args.name, overwrite=args.overwrite, archive_to=args.archive)
            mb = int(res.get("size_bytes") or 0) / (1024 * 1024)
            print(f"Saved '{res['save_name']}' -> {res['path']} ({mb:.1f} MB)")
        elif args.command == "load":
            res = load_save_and_wait(args.name, timeout_seconds=args.timeout)
            st = res["stats"]
            print(
                f"Loaded '{res['loaded']}' (city={res['city_name']}, date={st.get('date')}, "
                f"pop={st.get('population')}, paused={st.get('paused')})"
            )
    except SaveError as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
