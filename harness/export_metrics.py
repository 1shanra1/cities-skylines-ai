"""Host-only SQLite + CSV aggregator for Cities: Skylines eval runs.

Builds runs/evals.db with normalized `runs`, `timeseries`, and `milestones`
tables so any run can be queried, joined, or charted with SQL, pandas, or notebooks.
"""

from __future__ import annotations

import argparse
import csv
import json
import sqlite3
import sys
from pathlib import Path

from telemetry import build_run_summary, read_telemetry_rows

REPOSITORY = Path(__file__).resolve().parent.parent
RUNS = REPOSITORY / "runs"
DEFAULT_DB = RUNS / "evals.db"

RUN_COLUMNS: list[tuple[str, str]] = [
    ("run_id", "TEXT PRIMARY KEY"),
    ("agent", "TEXT"),
    ("model", "TEXT"),
    ("effort", "TEXT"),
    ("map_name", "TEXT"),
    ("environment", "TEXT"),
    ("title", "TEXT"),
    ("started", "TEXT"),
    ("ended", "TEXT"),
    ("end_reason", "TEXT"),
    ("bailout", "INTEGER"),
    ("sessions_count", "INTEGER"),
    ("duration_minutes_budget", "REAL"),
    ("duration_seconds", "REAL"),
    ("host_overhead_seconds", "REAL"),
    ("task_file", "TEXT"),
    ("task_hash", "TEXT"),
    ("git_commit", "TEXT"),
    ("telemetry_samples_count", "INTEGER"),
    ("start_game_date", "TEXT"),
    ("final_game_date", "TEXT"),
    ("final_game_frame", "INTEGER"),
    ("game_days_simulated", "REAL"),
    ("final_population", "INTEGER"),
    ("peak_population", "INTEGER"),
    ("final_money_cents", "INTEGER"),
    ("min_money_cents", "INTEGER"),
    ("final_cash_delta_cents", "INTEGER"),
    ("final_income_total_cents", "INTEGER"),
    ("final_expense_total_cents", "INTEGER"),
    ("final_loan_debt_cents", "INTEGER"),
    ("final_land_value_avg", "INTEGER"),
    ("final_city_asset_value_cents", "INTEGER"),
    ("final_city_value_cents", "INTEGER"),
    ("final_milestones_passed", "INTEGER"),
    ("final_latest_milestone", "TEXT"),
    ("final_owned_tiles", "INTEGER"),
    ("final_traffic_flow_pct", "INTEGER"),
    ("avg_traffic_flow_pct", "REAL"),
    ("min_traffic_flow_pct", "INTEGER"),
    ("final_road_congested_segments", "INTEGER"),
    ("final_road_length_m", "REAL"),
    ("final_transit_riders_total", "INTEGER"),
    ("final_transit_lines_total", "INTEGER"),
    ("final_happiness_overall", "INTEGER"),
    ("avg_happiness_overall", "REAL"),
    ("final_health_avg", "INTEGER"),
    ("final_unemployment_pct", "INTEGER"),
    ("final_crime_rate", "INTEGER"),
    ("final_fire_hazard", "INTEGER"),
    ("final_ground_pollution_pct", "INTEGER"),
    ("final_drinking_water_pollution_pct", "INTEGER"),
    ("final_noise_pollution_pct", "INTEGER"),
    ("final_sewage_treatment_pct", "INTEGER"),
    ("final_res_buildings_ground_polluted", "INTEGER"),
    ("final_res_buildings_noise_polluted", "INTEGER"),
    ("final_electricity_capacity_mw", "INTEGER"),
    ("final_electricity_consumption_mw", "INTEGER"),
    ("final_electricity_renewable_mw", "INTEGER"),
    ("final_electricity_clean_mw", "INTEGER"),
    ("final_landfill_fill_pct", "REAL"),
    ("final_incineration_ratio", "REAL"),
    ("final_edu_elem_rate", "INTEGER"),
    ("final_edu_high_rate", "INTEGER"),
    ("final_edu_uni_rate", "INTEGER"),
    ("final_avg_level_res", "REAL"),
    ("final_avg_level_com", "REAL"),
    ("final_avg_level_ind", "REAL"),
    ("final_avg_level_off", "REAL"),
    ("final_buildings_zoned_total", "INTEGER"),
    ("final_buildings_res_high", "INTEGER"),
    ("final_buildings_com_high", "INTEGER"),
    ("final_buildings_abandoned", "INTEGER"),
    ("final_buildings_parks", "INTEGER"),
    ("final_districts_count", "INTEGER"),
    ("final_specialized_districts_count", "INTEGER"),
    ("final_problems_total", "INTEGER"),
    ("max_problems_total", "INTEGER"),
    ("avg_demand_res", "REAL"),
    ("avg_demand_com", "REAL"),
    ("avg_demand_ind", "REAL"),
    ("total_tool_calls", "INTEGER"),
    ("failed_tool_calls", "INTEGER"),
    ("tool_error_rate", "REAL"),
    ("csai_commands_total", "INTEGER"),
    ("look_calls", "INTEGER"),
    ("preview_calls", "INTEGER"),
    ("advance_time_calls", "INTEGER"),
    ("bulldoze_calls", "INTEGER"),
    ("info_view_calls", "INTEGER"),
    ("notes_files_count", "INTEGER"),
    ("notes_total_bytes", "INTEGER"),
    ("input_tokens", "INTEGER"),
    ("output_tokens", "INTEGER"),
    ("cache_read_tokens", "INTEGER"),
    ("cache_creation_tokens", "INTEGER"),
    ("thinking_tokens", "INTEGER"),
    ("total_cost_usd", "REAL"),
    ("has_evolution_video", "INTEGER"),
    ("has_traffic_video", "INTEGER"),
    ("has_walkthrough_video", "INTEGER"),
    ("has_snapshots", "INTEGER"),
    ("summary_json", "TEXT"),
]

TIMESERIES_COLUMNS: list[tuple[str, str]] = [
    ("run_id", "TEXT NOT NULL"),
    ("sample_index", "INTEGER NOT NULL"),
    ("wall_time", "TEXT"),
    ("wall_seconds", "REAL"),
    ("session_index", "INTEGER"),
    ("trigger", "TEXT"),
    ("game_frame", "INTEGER"),
    ("game_date", "TEXT"),
    ("map_name", "TEXT"),
    ("environment", "TEXT"),
    ("city_name", "TEXT"),
    ("milestones_passed", "INTEGER"),
    ("latest_milestone", "TEXT"),
    ("owned_tiles", "INTEGER"),
    ("bailout_offered", "INTEGER"),
    ("population", "INTEGER"),
    ("population_delta", "INTEGER"),
    ("households", "INTEGER"),
    ("household_capacity", "INTEGER"),
    ("births", "INTEGER"),
    ("deaths", "INTEGER"),
    ("age_child", "INTEGER"),
    ("age_teen", "INTEGER"),
    ("age_young", "INTEGER"),
    ("age_adult", "INTEGER"),
    ("age_senior", "INTEGER"),
    ("avg_lifespan", "INTEGER"),
    ("demand_res", "INTEGER"),
    ("demand_com", "INTEGER"),
    ("demand_ind", "INTEGER"),
    ("money_cents", "INTEGER"),
    ("cash_delta_cents", "INTEGER"),
    ("income_total_cents", "INTEGER"),
    ("expense_total_cents", "INTEGER"),
    ("income_res_cents", "INTEGER"),
    ("income_com_cents", "INTEGER"),
    ("income_ind_cents", "INTEGER"),
    ("income_off_cents", "INTEGER"),
    ("income_transit_cents", "INTEGER"),
    ("income_tolls_cents", "INTEGER"),
    ("expense_roads_cents", "INTEGER"),
    ("expense_electricity_cents", "INTEGER"),
    ("expense_water_cents", "INTEGER"),
    ("expense_garbage_cents", "INTEGER"),
    ("expense_healthcare_cents", "INTEGER"),
    ("expense_fire_cents", "INTEGER"),
    ("expense_police_cents", "INTEGER"),
    ("expense_education_cents", "INTEGER"),
    ("expense_monuments_cents", "INTEGER"),
    ("expense_parks_cents", "INTEGER"),
    ("expense_transit_cents", "INTEGER"),
    ("expense_loans_cents", "INTEGER"),
    ("expense_policies_cents", "INTEGER"),
    ("loan_debt_cents", "INTEGER"),
    ("active_loans_count", "INTEGER"),
    ("land_value_avg", "INTEGER"),
    ("city_asset_value_cents", "INTEGER"),
    ("city_value_cents", "INTEGER"),
    ("tax_res_low", "INTEGER"),
    ("tax_res_high", "INTEGER"),
    ("tax_com_low", "INTEGER"),
    ("tax_com_high", "INTEGER"),
    ("tax_ind", "INTEGER"),
    ("tax_off", "INTEGER"),
    ("budget_electricity", "INTEGER"),
    ("budget_water", "INTEGER"),
    ("budget_garbage", "INTEGER"),
    ("budget_healthcare", "INTEGER"),
    ("budget_fire", "INTEGER"),
    ("budget_police", "INTEGER"),
    ("budget_education", "INTEGER"),
    ("budget_parks", "INTEGER"),
    ("budget_bus", "INTEGER"),
    ("budget_metro", "INTEGER"),
    ("budget_train", "INTEGER"),
    ("workers", "INTEGER"),
    ("workplaces", "INTEGER"),
    ("unemployment_pct", "INTEGER"),
    ("unemp_uneducated_pct", "REAL"),
    ("unemp_educated_pct", "REAL"),
    ("unemp_well_educated_pct", "REAL"),
    ("unemp_highly_educated_pct", "REAL"),
    ("vacancy_com_pct", "REAL"),
    ("vacancy_ind_pct", "REAL"),
    ("vacancy_off_pct", "REAL"),
    ("import_total", "INTEGER"),
    ("import_goods", "INTEGER"),
    ("import_oil", "INTEGER"),
    ("import_ore", "INTEGER"),
    ("import_forestry", "INTEGER"),
    ("import_agri", "INTEGER"),
    ("export_total", "INTEGER"),
    ("export_goods", "INTEGER"),
    ("export_oil", "INTEGER"),
    ("export_ore", "INTEGER"),
    ("export_forestry", "INTEGER"),
    ("export_agri", "INTEGER"),
    ("tourists_weekly", "INTEGER"),
    ("tourism_attractiveness", "INTEGER"),
    ("traffic_flow_pct", "INTEGER"),
    ("road_segments", "INTEGER"),
    ("road_congested_segments", "INTEGER"),
    ("road_severe_segments", "INTEGER"),
    ("road_length_m", "REAL"),
    ("highway_length_m", "REAL"),
    ("bridge_length_m", "REAL"),
    ("elevated_road_length_m", "REAL"),
    ("tunnel_length_m", "REAL"),
    ("pedestrian_path_length_m", "REAL"),
    ("rail_length_m", "REAL"),
    ("metro_length_m", "REAL"),
    ("pipe_length_m", "REAL"),
    ("powerline_length_m", "REAL"),
    ("active_vehicles", "INTEGER"),
    ("parked_vehicles", "INTEGER"),
    ("transit_riders_total", "INTEGER"),
    ("transit_riders_res", "INTEGER"),
    ("transit_riders_tour", "INTEGER"),
    ("transit_bus_riders", "INTEGER"),
    ("transit_metro_riders", "INTEGER"),
    ("transit_train_riders", "INTEGER"),
    ("transit_ship_riders", "INTEGER"),
    ("transit_plane_riders", "INTEGER"),
    ("transit_lines_total", "INTEGER"),
    ("transit_lines_bus", "INTEGER"),
    ("transit_lines_metro", "INTEGER"),
    ("transit_lines_train", "INTEGER"),
    ("transit_lines_active", "INTEGER"),
    ("transit_trips_saved_avg_pct", "INTEGER"),
    ("happiness_overall", "INTEGER"),
    ("happiness_res", "INTEGER"),
    ("happiness_com", "INTEGER"),
    ("happiness_ind", "INTEGER"),
    ("happiness_off", "INTEGER"),
    ("health_avg", "INTEGER"),
    ("sick_count", "INTEGER"),
    ("heal_capacity", "INTEGER"),
    ("dead_waiting", "INTEGER"),
    ("dead_stored", "INTEGER"),
    ("cemetery_capacity", "INTEGER"),
    ("cremation_capacity", "INTEGER"),
    ("crime_rate", "INTEGER"),
    ("criminals", "INTEGER"),
    ("jail_capacity", "INTEGER"),
    ("fire_hazard", "INTEGER"),
    ("ground_pollution_pct", "INTEGER"),
    ("drinking_water_pollution_pct", "INTEGER"),
    ("noise_pollution_pct", "INTEGER"),
    ("sewage_treated_capacity", "INTEGER"),
    ("sewage_raw_capacity", "INTEGER"),
    ("sewage_treatment_pct", "INTEGER"),
    ("res_buildings_ground_polluted", "INTEGER"),
    ("res_buildings_noise_polluted", "INTEGER"),
    ("electricity_capacity_mw", "INTEGER"),
    ("electricity_consumption_mw", "INTEGER"),
    ("electricity_renewable_mw", "INTEGER"),
    ("electricity_clean_mw", "INTEGER"),
    ("water_capacity", "INTEGER"),
    ("water_consumption", "INTEGER"),
    ("sewage_capacity", "INTEGER"),
    ("sewage_accumulation", "INTEGER"),
    ("garbage_production", "INTEGER"),
    ("incineration_capacity", "INTEGER"),
    ("landfill_stored", "INTEGER"),
    ("landfill_capacity", "INTEGER"),
    ("edu_uneducated", "INTEGER"),
    ("edu_educated", "INTEGER"),
    ("edu_well_educated", "INTEGER"),
    ("edu_highly_educated", "INTEGER"),
    ("edu_elem_rate", "INTEGER"),
    ("edu_elem_need", "INTEGER"),
    ("edu_elem_cap", "INTEGER"),
    ("edu_high_rate", "INTEGER"),
    ("edu_high_need", "INTEGER"),
    ("edu_high_cap", "INTEGER"),
    ("edu_uni_rate", "INTEGER"),
    ("edu_uni_need", "INTEGER"),
    ("edu_uni_cap", "INTEGER"),
    ("edu_library_visitors", "INTEGER"),
    ("edu_library_cap", "INTEGER"),
    ("avg_level_res", "REAL"),
    ("avg_level_com", "REAL"),
    ("avg_level_ind", "REAL"),
    ("avg_level_off", "REAL"),
    ("res_l1_pct", "INTEGER"),
    ("res_l2_pct", "INTEGER"),
    ("res_l3_pct", "INTEGER"),
    ("res_l4_pct", "INTEGER"),
    ("res_l5_pct", "INTEGER"),
    ("com_l1_pct", "INTEGER"),
    ("com_l2_pct", "INTEGER"),
    ("com_l3_pct", "INTEGER"),
    ("ind_l1_pct", "INTEGER"),
    ("ind_l2_pct", "INTEGER"),
    ("ind_l3_pct", "INTEGER"),
    ("off_l1_pct", "INTEGER"),
    ("off_l2_pct", "INTEGER"),
    ("off_l3_pct", "INTEGER"),
    ("buildings_zoned_total", "INTEGER"),
    ("buildings_res", "INTEGER"),
    ("buildings_res_low", "INTEGER"),
    ("buildings_res_high", "INTEGER"),
    ("buildings_com", "INTEGER"),
    ("buildings_com_low", "INTEGER"),
    ("buildings_com_high", "INTEGER"),
    ("buildings_ind", "INTEGER"),
    ("buildings_ind_generic", "INTEGER"),
    ("buildings_ind_farming", "INTEGER"),
    ("buildings_ind_forestry", "INTEGER"),
    ("buildings_ind_oil", "INTEGER"),
    ("buildings_ind_ore", "INTEGER"),
    ("buildings_off", "INTEGER"),
    ("buildings_service", "INTEGER"),
    ("buildings_parks", "INTEGER"),
    ("buildings_unique", "INTEGER"),
    ("buildings_abandoned", "INTEGER"),
    ("buildings_burned", "INTEGER"),
    ("buildings_collapsed", "INTEGER"),
    ("zoned_cells_total", "INTEGER"),
    ("zoned_cells_occupied", "INTEGER"),
    ("zoned_cells_res", "INTEGER"),
    ("zoned_cells_res_low", "INTEGER"),
    ("zoned_cells_res_high", "INTEGER"),
    ("zoned_cells_com", "INTEGER"),
    ("zoned_cells_com_low", "INTEGER"),
    ("zoned_cells_com_high", "INTEGER"),
    ("zoned_cells_ind", "INTEGER"),
    ("zoned_cells_off", "INTEGER"),
    ("districts_count", "INTEGER"),
    ("specialized_districts_count", "INTEGER"),
    ("city_policies_count", "INTEGER"),
    ("district_policies_count", "INTEGER"),
    ("trees_count", "INTEGER"),
    ("res_oil_avail", "INTEGER"),
    ("res_oil_used", "INTEGER"),
    ("res_ore_avail", "INTEGER"),
    ("res_ore_used", "INTEGER"),
    ("res_forest_avail", "INTEGER"),
    ("res_forest_used", "INTEGER"),
    ("res_fertile_avail", "INTEGER"),
    ("res_fertile_used", "INTEGER"),
    ("problems_total", "INTEGER"),
    ("problems_normal", "INTEGER"),
    ("problems_major", "INTEGER"),
    ("problems_fatal", "INTEGER"),
    ("problems_summary", "TEXT"),
]

MILESTONE_COLUMNS: list[tuple[str, str]] = [
    ("run_id", "TEXT NOT NULL"),
    ("milestone_index", "INTEGER NOT NULL"),
    ("milestone_name", "TEXT"),
    ("game_frame", "INTEGER"),
    ("game_date", "TEXT"),
    ("wall_seconds", "REAL"),
]


def _ensure_schema(conn: sqlite3.Connection) -> None:
    conn.execute("PRAGMA foreign_keys = ON")
    run_cols_sql = ", ".join(f"{name} {coltype}" for name, coltype in RUN_COLUMNS)
    ts_cols_sql = ", ".join(f"{name} {coltype}" for name, coltype in TIMESERIES_COLUMNS)
    ms_cols_sql = ", ".join(f"{name} {coltype}" for name, coltype in MILESTONE_COLUMNS)

    conn.execute(f"CREATE TABLE IF NOT EXISTS runs ({run_cols_sql})")
    conn.execute(
        f"CREATE TABLE IF NOT EXISTS timeseries ({ts_cols_sql}, "
        "PRIMARY KEY (run_id, sample_index), "
        "FOREIGN KEY (run_id) REFERENCES runs(run_id) ON DELETE CASCADE)"
    )
    conn.execute(
        f"CREATE TABLE IF NOT EXISTS milestones ({ms_cols_sql}, "
        "PRIMARY KEY (run_id, milestone_index), "
        "FOREIGN KEY (run_id) REFERENCES runs(run_id) ON DELETE CASCADE)"
    )

    for table, cols in (("runs", RUN_COLUMNS), ("timeseries", TIMESERIES_COLUMNS), ("milestones", MILESTONE_COLUMNS)):
        existing = {row[1] for row in conn.execute(f"PRAGMA table_info({table})").fetchall()}
        for name, coltype in cols:
            if name not in existing:
                conn.execute(f"ALTER TABLE {table} ADD COLUMN {name} {coltype.replace(' PRIMARY KEY', '').replace(' NOT NULL', '')}")

    conn.execute("CREATE INDEX IF NOT EXISTS idx_runs_model_map ON runs(model, map_name)")
    conn.execute("CREATE INDEX IF NOT EXISTS idx_ts_run_frame ON timeseries(run_id, game_frame)")
    conn.execute("CREATE INDEX IF NOT EXISTS idx_ts_run_wall ON timeseries(run_id, wall_seconds)")
    conn.execute("CREATE INDEX IF NOT EXISTS idx_ts_run_trigger ON timeseries(run_id, trigger)")


def _coerce_value(val, coltype: str):
    if val is None:
        return None
    if isinstance(val, bool):
        return 1 if val else 0
    if isinstance(val, (list, dict)):
        return json.dumps(val, separators=(",", ":"))
    if "INTEGER" in coltype:
        try:
            return int(val)
        except (TypeError, ValueError):
            return None
    if "REAL" in coltype:
        try:
            return float(val)
        except (TypeError, ValueError):
            return None
    return str(val)


def upsert_run(run_logs: Path, db_path: Path = DEFAULT_DB) -> tuple[bool, int]:
    summary = build_run_summary(run_logs)
    if summary is None:
        return False, 0
    rows = read_telemetry_rows(run_logs)

    db_path.parent.mkdir(parents=True, exist_ok=True)
    with sqlite3.connect(db_path) as conn:
        _ensure_schema(conn)
        run_names = [name for name, _ in RUN_COLUMNS]
        placeholders = ", ".join("?" for _ in run_names)
        run_values = []
        for name, coltype in RUN_COLUMNS:
            if name == "summary_json":
                run_values.append(json.dumps(summary, separators=(",", ":")))
            else:
                run_values.append(_coerce_value(summary.get(name), coltype))
        conn.execute(
            f"INSERT OR REPLACE INTO runs ({', '.join(run_names)}) VALUES ({placeholders})",
            run_values,
        )

        conn.execute("DELETE FROM timeseries WHERE run_id = ?", (run_logs.name,))
        if rows:
            ts_names = [name for name, _ in TIMESERIES_COLUMNS]
            ts_placeholders = ", ".join("?" for _ in ts_names)
            batch = []
            for idx, r in enumerate(rows):
                vals = []
                for name, coltype in TIMESERIES_COLUMNS:
                    if name == "run_id":
                        vals.append(run_logs.name)
                    elif name == "sample_index":
                        vals.append(int(r.get("sample_index") if r.get("sample_index") is not None else idx))
                    elif name == "drinking_water_pollution_pct":
                        raw_v = r.get("drinking_water_pollution_pct")
                        if raw_v is None:
                            raw_v = r.get("water_pollution_pct")
                        vals.append(_coerce_value(raw_v, coltype))
                    else:
                        vals.append(_coerce_value(r.get(name), coltype))
                batch.append(vals)
            conn.executemany(
                f"INSERT OR REPLACE INTO timeseries ({', '.join(ts_names)}) VALUES ({ts_placeholders})",
                batch,
            )

        conn.execute("DELETE FROM milestones WHERE run_id = ?", (run_logs.name,))
        ms_rows = summary.get("milestones_timeline") or []
        if ms_rows:
            ms_names = [name for name, _ in MILESTONE_COLUMNS]
            ms_placeholders = ", ".join("?" for _ in ms_names)
            ms_batch = [
                [
                    run_logs.name if name == "run_id" else _coerce_value(m.get(name), coltype)
                    for name, coltype in MILESTONE_COLUMNS
                ]
                for m in ms_rows
            ]
            conn.executemany(
                f"INSERT OR REPLACE INTO milestones ({', '.join(ms_names)}) VALUES ({ms_placeholders})",
                ms_batch,
            )
        conn.commit()
    return True, len(rows)


def refresh_database(db_path: Path = DEFAULT_DB, runs_dir: Path = RUNS) -> tuple[int, int]:
    runs_indexed = 0
    total_samples = 0
    present_ids: set[str] = set()
    if runs_dir.is_dir():
        for folder in sorted(runs_dir.iterdir()):
            if not folder.is_dir() or not (folder / "run.json").is_file():
                continue
            ok, n = upsert_run(folder, db_path=db_path)
            if ok:
                present_ids.add(folder.name)
                runs_indexed += 1
                total_samples += n

    if db_path.is_file():
        with sqlite3.connect(db_path) as conn:
            _ensure_schema(conn)
            existing = {row[0] for row in conn.execute("SELECT run_id FROM runs").fetchall()}
            stale = existing - present_ids
            for rid in stale:
                conn.execute("DELETE FROM runs WHERE run_id = ?", (rid,))
            if stale:
                conn.commit()
    return runs_indexed, total_samples


def export_csvs(db_path: Path, csv_dir: Path) -> None:
    csv_dir.mkdir(parents=True, exist_ok=True)
    with sqlite3.connect(db_path) as conn:
        for table in ("runs", "timeseries", "milestones"):
            cursor = conn.execute(f"SELECT * FROM {table}")
            cols = [desc[0] for desc in cursor.description]
            out_file = csv_dir / f"{table}.csv"
            with out_file.open("w", newline="") as handle:
                writer = csv.writer(handle)
                writer.writerow(cols)
                writer.writerows(cursor.fetchall())


def main() -> int:
    parser = argparse.ArgumentParser(description="Build/refresh the queryable SQLite eval database (runs/evals.db).")
    parser.add_argument("--db", type=Path, default=DEFAULT_DB, help="SQLite database path (default runs/evals.db)")
    parser.add_argument("--run", help="upsert a single run ID or path instead of scanning all runs/")
    parser.add_argument("--csv-dir", type=Path, help="also export runs.csv, timeseries.csv, and milestones.csv to this folder")
    args = parser.parse_args()

    if args.run:
        candidate = Path(args.run)
        run_dir = candidate.resolve() if candidate.is_dir() else (RUNS / args.run)
        if not (run_dir / "run.json").is_file():
            print(f"Error: run not found: {args.run}", file=sys.stderr)
            return 1
        ok, n = upsert_run(run_dir, db_path=args.db)
        print(f"Indexed {run_dir.name} ({n} telemetry rows) into {args.db}")
    else:
        runs_count, sample_count = refresh_database(db_path=args.db)
        print(f"Refreshed {args.db}: {runs_count} runs, {sample_count} telemetry rows")

    if args.csv_dir:
        export_csvs(args.db, args.csv_dir.resolve())
        print(f"Exported CSV tables to {args.csv_dir.resolve()}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
