# Cities: Skylines AI

A C# Unity mod, Python CLI, and sandbox runner that let AI agents play *Cities: Skylines* from the terminal inside their native coding harnesses.

Full write-up (with 11-hour timelapses and street-level tours): [City Painting with AI](https://ishanr.ai/writing/cities-skylines-ai)

![System Architecture](assets/system-architecture.png)

## How It Works

Each agent runs inside an isolated Linux container (via Apple's `container` CLI on macOS) using its native coding harness and interacts with the live game through the `csai` CLI. A host-side TCP bridge forwards commands to a custom C# Unity mod inside *Cities: Skylines*, which executes actions on the game's main/simulation threads and returns structured state plus top-down screenshots overlaid with world-coordinate grids.

## Codebase Overview

### `harness/` (Python CLI, Sandbox Runner & Observability)

**Runner, Sandbox & Agents**
- `run_agent.py` — Main entry point for starting or resuming an agent run, setting up the isolated workspace, host bridge, and telemetry recorder.
- `sandbox.py` — Manages the Linux container lifecycle (Apple `container` CLI), workspace mounts, and the host-side `GameBridge` proxy between the sandbox and the Unity mod.
- `agents.py` — Driver definitions and isolated config wiring for running models in their native coding harnesses (Claude Code, Antigravity CLI).
- `Containerfile` — Container image definition with Python, `uv`, and agent CLI tools.
- `saves.py` — Host-only save/load automation for reproducible starting states (never exposed inside the sandbox).
- `prompts/` — System prompt (`system.md`), open-ended build prompts, challenge scenarios, and feature test prompts.

**`csai` CLI & Formatting Modules**
- `csai.py` — CLI entry point exposed to agents inside the sandbox; sends commands over the bridge and formats responses.
- `cli.py` — Shared CLI argument parsing and screenshot/camera command helpers.
- `map_grid.py` — Renders adaptive world-coordinate grids, map borders, and info-view legend bars onto game screenshots.
- `build_menu.py` — Formats available buildings, roads, and unlockable items with costs and requirements.
- `network_lines.py` — Formats road, pipe, and power-line queries, segments, and junctions.
- `zone_blocks.py` — Formats zoning blocks, grid orientations, and occupancy data.
- `collisions.py` — Formats build-preview collision reports with clean display names and coordinates.
- `problems.py` — Groups active city warning icons by problem type, street name, and exact coordinates.
- `economy.py` — Formats city budget, taxes, cashflow, loans, and service funding tables.
- `districts.py` — Formats district boundaries, specializations, and city/district policies.
- `inspect_object.py` — Formats detailed inspection cards for individual buildings, roads, junctions, vehicles, and citizens.
- `terrain.py` — Formats terrain elevation probes, water depth, and terraforming previews.
- `history.py` — Formats historical city statistics time series.

**Telemetry, Replay & Cinema**
- `telemetry.py` — Host-only recorder that captures periodic city snapshots, map renders, and metrics to `runs/<run_id>/`.
- `view_runs.py` — Local web server serving run transcripts, metrics, and timelapses.
- `viewer.html` — Interactive web UI for inspecting run logs, timelines, and city growth.
- `export_metrics.py` — Aggregates run logs into a normalized SQLite database (`runs/evals.db`) and CSVs.
- `cinema.py` — Generates city growth timelapses, HUD overlays, and smooth scripted aerial/street camera tours via `ffmpeg`.

### `mod/` (C# Unity Mod)

**Mod Entrypoint, Threading & IPC**
- `CitiesSkylinesAI.csproj` — .NET 3.5 project referencing local *Cities: Skylines* managed DLLs (not copied or bundled).
- `CsaiMod.cs` / `CsaiLoading.cs` / `CsaiAssemblyVersion.cs` — `ICities` mod registration, level-load hooks, and assembly versioning.
- `CsaiBridge.cs` / `CsaiBridgeFormat.cs` / `CsaiJson.cs` — Local TCP server (`127.0.0.1:47800`) parsing requests, dispatching commands, and formatting JSON responses.
- `CsaiCommands.cs` / `CsaiArguments.cs` / `CsaiTargets.cs` — Command router, argument parsing, and coordinate/ID target resolution.
- `CsaiMainThread.cs` / `CsaiSimulationThread.cs` — Thread-safe marshaling between the TCP listener, Unity's main thread, and the simulation thread.

**Observation, Camera & Rendering**
- `CsaiScreenshot.cs` — Top-down orthographic/perspective screenshot capture with haze removal and overlay support.
- `CsaiInfoViews.cs` — Toggles in-game info views (electricity, water, traffic, zoning, pollution, land value, transit, etc.) and extracts legend metadata.
- `CsaiPreviewOverlay.cs` — Renders live blue build previews (straight/curved roads, bridges, buildings, zones) directly into screenshots before committing.
- `CsaiCinema.cs` — Scripted orbital, street-level, and timelapse camera controller for video capture.
- `CsaiTelemetry.cs` / `CsaiStatistics.cs` / `CsaiCity.cs` / `CsaiDemand.cs` — City metrics, historical statistics extraction, RCI demand, and milestone state.
- `CsaiProblems.cs` / `CsaiInspect.cs` / `CsaiTrafficRoutes.cs` / `CsaiUiDump.cs` — Active warning enumeration, object inspection, traffic route queries, and UI debugging.

**City Building & Simulation Control**
- `CsaiNetworkBuilder.cs` / `CsaiNetworkUpgrader.cs` / `CsaiNetworkLookup.cs` / `CsaiNetworkNames.cs` / `CsaiNetworks.cs` — Road, bridge, tunnel, pipe, and power-line placement, upgrading, snapping, and querying.
- `CsaiJunctions.cs` — Traffic light and stop-sign configuration at intersections.
- `CsaiZoning.cs` / `CsaiZoneLookup.cs` / `CsaiZoneTypes.cs` — Painting/clearing residential, commercial, industrial, and office zones.
- `CsaiBuildingPlacer.cs` / `CsaiBuildingActions.cs` / `CsaiBuildingTypes.cs` / `CsaiBuildings.cs` / `CsaiCollisions.cs` / `CsaiToolErrors.cs` — Service/utility/landmark placement, relocation, on/off toggles, and collision checks.
- `CsaiBulldozer.cs` — Demolishing buildings, network segments, and trees.
- `CsaiTransit.cs` / `CsaiTransitBuilder.cs` — Bus, metro, train, and other public transit line creation and stop management.
- `CsaiEconomy.cs` / `CsaiDistricts.cs` / `CsaiPolicies.cs` / `CsaiMapTiles.cs` — Budgets, tax rates, loans, district painting, specializations, policies, and map tile purchases.
- `CsaiTerrain.cs` / `CsaiTrees.cs` — Elevation queries, terraforming brushes, and tree placement.
- `CsaiClock.cs` / `CsaiPopUps.cs` / `CsaiSaves.cs` / `CsaiSession.cs` — Simulation pause/speed control, milestone popup dismissal, and save/load management.

## Requirements & Quick Start

Built and tested on **macOS (Apple Silicon)** with *Cities: Skylines* (Steam).

1. **Build the Unity mod** (requires .NET SDK; outputs `CitiesSkylinesAI.dll` into your local *Cities: Skylines* `Addons/Mods/` directory):
   ```bash
   dotnet build mod -c Release
   ```
   Launch *Cities: Skylines*, enable **CitiesSkylinesAI** in Content Manager → Mods, and load a city.

2. **Install Python dependencies** (requires `uv` and Apple's `container` CLI for sandboxed runs):
   ```bash
   uv sync
   ```

3. **Run an agent** (with a city loaded in the game):
   ```bash
   uv run harness/run_agent.py --task harness/prompts/smoke-test.md
   ```

4. **Inspect runs locally** in the web viewer (`http://127.0.0.1:8765`):
   ```bash
   uv run harness/view_runs.py
   ```

## License

MIT License — see [LICENSE](LICENSE). *Cities: Skylines* game libraries and assets are the property of Paradox Interactive / Colossal Order and are not included in this repository.
