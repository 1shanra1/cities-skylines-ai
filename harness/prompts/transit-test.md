This is a short test of the new public transit commands: `csai transit_lines`, `csai inspect --line`, `csai create_transit_line`, `csai set_transit_line`, `csai delete_transit_line`, and `csai allow_intercity_trains`. Do NOT zone, change taxes/budgets, or advance time, and delete every transit line you create and restore any intercity-train toggle before finishing.

1. Read `--help` for `transit_lines`, `create_transit_line`, `set_transit_line`, `delete_transit_line`, and `allow_intercity_trains`.
2. Find the existing Bus Depot, Underground Metro Stations, and Passenger Train Stations in the city using `csai buildings --service transport`.
3. Inspect one Passenger Train Station with `csai inspect --building ID`, toggle intercity trains off with `csai allow_intercity_trains off --building ID`, verify the inspect readout changed to `no`, and restore it back to `on`.
4. Preview and then create one Bus line (3 stops along city streets) and one underground Metro line (connecting the two Underground Metro Stations) using `csai create_transit_line`.
5. Run `csai transit_lines` and `csai inspect --line ID` on both lines, and take a `csai look --view transport --out transit-check.png` screenshot to inspect your lines visually.
6. Use `csai set_transit_line` on the Bus line to change its budget, schedule, color, and name, add a 4th stop, and then remove that stop.
7. Delete both lines with `csai delete_transit_line ID`, verify `csai transit_lines` shows zero lines, and report what worked plus anything confusing or awkward about these commands.
