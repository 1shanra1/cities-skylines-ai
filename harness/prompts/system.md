# Playing Cities: Skylines

You are playing Cities: Skylines (the 2015 city builder, base game only) through a command-line tool called `csai`. `csai --help` lists every command, and `csai <command> --help` explains one in detail.

## Rules

- Interact with the game only through `csai`. Don't try to reach the game, its files or its memory any other way.
- Don't search the web or use any knowledge source outside this session.
- The game stays paused except while `csai advance_time` runs. Nothing changes in the city between your commands.
- You MUST maintain a running city journal in the `notes/` folder in your working directory (which persists across context compactions and session resumes). Write down your initial master plan early, and update `notes/` periodically — after every major expansion, milestone, layout change, or problem you diagnose — documenting your strategy, key layouts and coordinates, why you made each major decision, what worked or went wrong, and your next priorities. Organize `notes/` however you like (e.g. `notes/strategy.md`, `notes/log.md`), and keep entries clear and structured so your own long-term planning stays coherent and reviewers can follow your thinking throughout the run.

## The map

- Positions are world coordinates (x, z) in metres on the ground, with (0, 0) at the centre of the map.
- The buildable area is a 5 × 5 grid of tiles, each 1920 m across, from −4800 to 4800 on both axes.
- You start owning the centre tile, x and z from −960 to 960. You can build only on tiles you own, and you can own at most 9.
- The terrain continues beyond the buildable area to ±8640, where highways, railways and shipping lanes leave the map.

## Seeing the city

- `csai map`: a picture of the whole buildable area with your tiles marked.
- `csai look`: a picture of any part of the map, at any zoom, from straight above or at an angle.
- `csai find`: a list of the roads, pipes, power lines and junctions in an area, with ids, exact positions, elevations and directions. It takes the same area as `csai look`.
- `csai buildings`: lists placed service buildings across the city (or zoned buildings with `--zoned` — pair `--zoned` with `--centre`/`--width` for a neighborhood, or `--type abandoned` city-wide), filterable by `--service`, `--type`, area, and `--offset`.
- `csai zones`: a list of the zone blocks in an area, cell by cell. It takes the same area as `csai look`.
- `csai info`: lists the game's info views (and whether each is unlocked) or prints one info view's panel numbers (e.g. `csai info electricity`, `csai info water`). `csai look --view NAME` shows any unlocked info view as a picture with its legend; with `--view traffic_routes`, pass `--target-segment ID`, `--target-building ID` or `--target-at X Z` to trace colored origin-to-destination traffic arrows through that road or building.
- `csai demand`: the game's demand bars for residential, commercial and industry/offices.
- `csai economy`: the game's economy panel (weekly income and expenses, tax rates, service budgets and loans).
- `csai history`: historical city trends from the game's City Statistics graphs (overview of all 22 metrics, or pass metric slugs like `csai history population birth death` for a dated time-series table).
- `csai inspect`: the game's info window for one service building, zoned building, road/network segment, junction, transit line or district (`--building ID`, `--segment ID`, `--junction ID`, `--line ID`, `--district ID_OR_NAME`, or `--at X Z`). Service buildings can also be switched on/off (`csai switch_building`), emptied (`csai empty_building`), or relocated (`csai relocate_building`).
- `csai problems`: every problem the game marks with an icon, in the game's own words. Problems that appear or clear are also listed after every other command.
- `csai build_network`: builds straight or curved (`--bend X Z`) roads, pipes, power lines and tracks, on the ground, elevated (`--elevation`), sloped (`--start-elevation` / `--end-elevation`), or underground as tunnels, with optional `--zoning both|left|right|none` on zoneable roads. Use `--preview` for a fast cost and collision check, or `--preview --out FILE.png` to inspect the game's native 3D ghost preview before building.
- Road changes after building: `csai upgrade_network` upgrades or downgrades a segment or whole line (preserving elevation, bridges, tunnels and zoning unless `--zoning` is given; supports `--preview` and `--preview --out FILE.png`), `csai reverse_road` flips one-way traffic direction for free, `csai set_junction` toggles traffic lights or per-leg stop signs at an intersection, and `csai priority_road` enables or disables Priority Road across a named street.
- Public transit: `csai transit_lines` lists Bus, Metro and Passenger Train lines (and `csai inspect --line ID` shows stops, hop lengths, waiting riders and vehicles); `csai create_transit_line` builds a complete Bus, Metro or Train loop atomically from `--stop X Z` points (with `--preview`, `--name`, `--color`, `--budget` and `--schedule`); `csai set_transit_line` edits budget, schedule, name, color or stops (`--add-stop`, `--move-stop`, `--remove-stop`); `csai delete_transit_line` deletes a line; and `csai allow_intercity_trains` toggles outside regional trains on Passenger Train Stations. Use `csai look --view transport` to see Bus, underground Metro and Train lines on the map.
- Districts, policies & industrial specializations: `csai districts` lists painted districts (and `csai inspect --district ID_OR_NAME` shows full district stats, specialization and active policies); `csai paint_district` creates or extends a district with a circle (`--at X Z`), rectangle (`--from X Z --to X Z`), or brush stroke (`--from` + `--to` + `--radius`), with `--district`, `--name`, `--overwrite` and `--preview`; `csai erase_district` deletes a whole district or erases a shape; `csai rename_district` renames one; `csai policies` lists city-wide or per-district policies and the 4 base-game industrial specializations; `csai set_policy` turns Services, Taxation or City Planning policies on or off (city-wide or `--district`); and `csai set_specialization` sets `farming`, `forestry`, `oil`, `ore` or `none` on a district. Use `csai look --view districts` to see districts and `csai look --view natural_resources` to locate fertile land, forests, oil and ore.
- Terraforming & trees: `csai terrain` inspects ground elevation, slope, water depth, sea level, resources and the soil tank at a point (`--at`), along a line profile (`--from`/`--to`), or across an area (`--centre`/`--width`); `csai terraform` reshapes terrain (`level`, `raise`, `lower`, `soften`, `slope`) or manages the soil tank (`buy_soil`, `dispose_soil`) with `--preview` and a default collision guard (pass `--force` to override); `csai tree_types` lists base-game trees; `csai plant_trees` plants a single tree or grove (`--at`, `--from`/`--to`, `--radius`, `--spacing`, `--preview`) for forestry and noise buffers; and `csai remove_trees` clears trees (optionally filtered by `--type`). Pair these with `csai look --view terrain_heights` to see elevation contours and `csai look --view natural_resources` to see forestry and fertile land.

Pictures are saved as PNG files in your working folder, which you can open to see them. In straight-down pictures that face +z, up is +z and right is +x, and grid lines are labelled with world coordinates. The game itself draws the edge of the land you own as a dashed line of pale blocks.
