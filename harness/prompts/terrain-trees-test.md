This is a short test of the new terraforming and tree commands: `csai terrain`, `csai terraform`, `csai tree_types`, `csai plant_trees`, and `csai remove_trees`. Do NOT zone, build roads/buildings, change taxes/budgets, or advance time, and restore your terraformed patch and remove every tree you plant before finishing.

1. Read `--help` for `terrain`, `terraform`, `tree_types`, `plant_trees`, and `remove_trees`.
2. Inspect the map visually and numerically:
   - Take a contour picture with `csai look --view terrain_heights --out contours-before.png` and a natural resources picture with `csai look --view natural_resources --out resources-before.png`.
   - Run `csai terrain` in all three modes on owned land: point (`--at X Z`), line profile (`--from X Z --to X Z`), and area summary (`--centre X Z --width 200`), noting elevations, slopes, sea level, and soil tank status.
3. Verify the structure collision guard: pick a point next to an existing road or building and run `csai terraform raise --at X Z --radius 25 --delta 3 --preview` (without `--force`) to confirm overlapping structures are listed and terraforming would be refused.
4. Pick a small empty patch of owned land clear of roads, buildings, water, and fertile farmland:
   - Preview raising or levelling it with `csai terraform` (`--preview`), checking cost, soil tank delta, and elevation change.
   - Apply the terraform edit (`csai terraform raise` or `level`), then verify the change both numerically (`csai terrain --at X Z`) and visually (`csai look --view terrain_heights --out contours-after.png`).
   - Restore or flatten the patch back cleanly with `csai terraform level --height <original_y>` (or `lower`), checking `csai terrain --at X Z` afterward.
5. List available base-game trees with `csai tree_types`.
6. On empty, non-fertile owned land (check `csai terrain --at X Z` so `fertile` is false and you don't overwrite fertile farmland!):
   - Preview planting a grove with `csai plant_trees --type "<species>" --at X Z --radius 40 --spacing 14 --preview`, then plant it.
   - Verify forest coverage turns green immediately while paused with `csai look --view natural_resources --out resources-after.png` and `csai terrain --at X Z`.
7. Clean up: preview and remove the trees you planted with `csai remove_trees` (testing `--preview` first, then removing them), confirm the grove is cleared via `csai terrain --at X Z`, and report what worked plus anything confusing or awkward about these commands.
