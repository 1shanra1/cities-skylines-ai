import argparse
from pathlib import Path

DEFAULT_PIXELS = 1536
DEFAULT_AREA_WIDTH = 1920.0
STRAIGHT_DOWN = 90.0
FACING_POSITIVE_Z = 0.0
BULLDOZE_LAYERS = ("surface", "pipes", "tunnels")
UPGRADE_LAYERS = ("surface", "tunnels")
ZONING_SIDES = ("both", "left", "right", "none")


def parse_arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser(prog="csai", description="Play Cities: Skylines.")
    commands = parser.add_subparsers(dest="command", required=True)
    add_view_commands(commands)
    add_action_commands(commands)
    arguments = parser.parse_args()
    validate_arguments(parser, arguments)
    return arguments


def add_view_commands(commands) -> None:
    add_command(commands, "stats", "in-game date, population and money")

    overview = add_command(commands, "map", "save a picture of the whole buildable area with your tiles marked")
    overview.add_argument("--pixels", type=int, default=DEFAULT_PIXELS, help="picture width and height in pixels")
    overview.add_argument("--out", type=Path, default=Path("map.png"), help="where to save the PNG")

    view = add_command(commands, "look", "save a picture of part of the map, from straight above or at an angle", LOOK_GUIDE)
    add_area_args(view, centre_help="ground point in the middle of the picture", width_help="ground across the picture, in metres")
    view.add_argument("--tilt", type=float, default=STRAIGHT_DOWN, metavar="DEGREES", help="90 is straight down")
    view.add_argument("--rotation", type=float, default=FACING_POSITIVE_Z, metavar="DEGREES", help="0 faces +z, 90 faces +x")
    view.add_argument("--pixels", type=int, default=DEFAULT_PIXELS, help="picture width and height in pixels")
    view.add_argument("--out", type=Path, default=Path("look.png"), help="where to save the PNG")
    view.add_argument("--no-grid", action="store_true", help="leave out the coordinate grid")
    overlays = view.add_mutually_exclusive_group()
    overlays.add_argument("--zones", action="store_true", help="show the zone grid, as the game does while zoning")
    overlays.add_argument("--view", metavar="NAME", help="show one of the game's info views (csai info lists them)")
    view.add_argument("--tab", metavar="TAB", help="sub-tab for a tabbed --view, for example 'deathcare' or 'high_school'")
    route_target = view.add_mutually_exclusive_group()
    route_target.add_argument("--target-segment", type=int, metavar="ID", help="with --view traffic_routes, trace traffic routes passing through this road segment")
    route_target.add_argument("--target-building", type=int, metavar="ID", help="with --view traffic_routes, trace traffic routes heading to this building")
    add_point_arg(route_target, "--target-at", "with --view traffic_routes, trace traffic routes through the road or building at this point")

    lookup = add_command(commands, "find", "list the networks and junctions in an area", FIND_GUIDE)
    add_area_args(lookup)
    lookup.add_argument("--segments", action="store_true", help="list every segment instead of joined lines")

    placed = add_command(commands, "buildings", "list placed service buildings or zoned buildings across the city or in an area", BUILDINGS_GUIDE)
    placed.add_argument("--zoned", action="store_true", help="list zoned residential, commercial, industrial and office buildings instead of service buildings")
    placed.add_argument("--service", metavar="NAME", help="filter by service or zone name (case-insensitive substring, e.g. 'water', 'electricity', 'residential')")
    placed.add_argument("--type", dest="building_type", metavar="NAME", help="filter by building type, name or state (case-insensitive substring, e.g. 'wind', 'landfill', 'abandoned')")
    add_area_args(placed, centre_default=None, centre_help="only list buildings in this square area")
    placed.add_argument("--offset", type=int, default=0, metavar="N", help="skip the first N matching buildings to page through large lists")

    blocks = add_command(commands, "zones", "list the zone blocks and their cells in an area", ZONES_GUIDE)
    add_area_args(blocks)

    trouble = add_command(commands, "problems", "list every problem icon in the city, grouped by problem and street", PROBLEMS_GUIDE)
    add_area_args(trouble, centre_default=None, centre_help="only list problems in this area")

    info_cmd = add_command(commands, "info", "list the game's info views or print one info view's panel numbers", INFO_GUIDE)
    info_cmd.add_argument("view", nargs="?", help="info view name or slug to inspect, for example 'electricity' or 'traffic'")
    info_cmd.add_argument("--guide", action="store_true", help="include the game's built-in advisor explanation for this view")

    add_command(commands, "demand", "the game's residential, commercial and industry or office demand bars",
                "Print the game's three zone demand bars: the text the game shows when you point at "
                "each bar, and how full the bar is, from 0 to 100.")

    econ = add_command(commands, "economy", "income, expenses, tax rates, service budgets and loans", ECONOMY_GUIDE)
    econ.add_argument("--details", action="store_true", help="include per-level zone, transit mode, tourism and road-toll breakdowns")

    inspect_cmd = add_command(commands, "inspect", "read a building, road, junction, transit line or district's info window", INSPECT_GUIDE)
    inspect_target = inspect_cmd.add_mutually_exclusive_group(required=True)
    add_point_arg(inspect_target, "--at", "ground point to inspect")
    inspect_target.add_argument("--segment", type=int, metavar="ID", help="network segment id to inspect")
    inspect_target.add_argument("--building", type=int, metavar="ID", help="building id to inspect")
    inspect_target.add_argument("--junction", type=int, metavar="ID", help="junction id to inspect (from csai find or csai inspect --segment)")
    inspect_target.add_argument("--line", type=int, metavar="ID", help="public transit line id to inspect (from csai transit_lines)")
    inspect_target.add_argument("--district", metavar="ID_OR_NAME", help="district id or name to inspect (from csai districts)")
    inspect_cmd.add_argument("--layer", choices=BULLDOZE_LAYERS, help="which layer to hit with --at (default: surface)")

    transit_list = add_command(commands, "transit_lines", "list bus, metro and passenger train lines with ridership, stops and vehicle counts", TRANSIT_LINES_GUIDE)
    transit_list.add_argument("--mode", choices=("bus", "metro", "train"), help="show only lines of this transit mode")

    add_command(commands, "districts", "list painted districts with area, population, jobs, specialization and policies", DISTRICTS_GUIDE)

    policies_cmd = add_command(commands, "policies", "list city-wide or district policies and industrial specializations", POLICIES_GUIDE)
    policies_cmd.add_argument("--district", metavar="ID_OR_NAME", help="show policy states for one district (default: city-wide)")
    policies_cmd.add_argument(
        "--category",
        choices=("services", "taxation", "city_planning", "specialization"),
        help="filter to one category",
    )

    terrain_cmd = add_command(commands, "terrain", "inspect ground elevation, slope, water, resources and soil tank", TERRAIN_GUIDE)
    add_point_arg(terrain_cmd, "--at", "ground point to sample elevation, slope, water and resources")
    add_point_arg(terrain_cmd, "--from", "start point of a terrain elevation profile", dest="start")
    add_point_arg(terrain_cmd, "--to", "end point of a terrain elevation profile", dest="end")
    add_point_arg(terrain_cmd, "--centre", "centre of a square area to summarize terrain stats")
    terrain_cmd.add_argument("--width", type=float, metavar="METRES", help="width of the square area with --centre (16 to 1920 m; default 200)")

    history_cmd = add_command(commands, "history", "historical city statistics trends and dated time-series (City Statistics panel)", HISTORY_GUIDE)
    history_cmd.add_argument("metrics", nargs="*", metavar="METRIC", help="optional metric slugs or names to plot as a dated table (omit for overview of all 22 metrics)")
    history_cmd.add_argument("--points", type=int, default=16, metavar="N", help="number of evenly spaced time points to show (1 to 256; default 16)")


def add_action_commands(commands) -> None:
    advance = add_command(commands, "advance_time", "let game time pass, then pause again")
    advance.add_argument("days", type=float, help="game days to run, for example 7")

    add_command(commands, "network_types", "list the roads, pipes and other networks, unlocked and locked")

    network = add_command(commands, "build_network", "build one straight or curved road, pipe, power line or other network", BUILD_NETWORK_GUIDE)
    network.add_argument("type", help="the network's name as the game shows it, for example 'Two-Lane Road'. csai network_types lists them")
    add_point_arg(network, "--from", "start point in world coordinates", dest="start", required=True)
    add_point_arg(network, "--bend", "optional curve corner point (the road arcs smoothly inside this corner)", dest="bend")
    add_point_arg(network, "--to", "end point in world coordinates", dest="end", required=True)
    network.add_argument("--elevation", type=float, metavar="METRES", help="flat height above or below terrain in 3 m steps (e.g. 12 for overpass, 36 for bridge, -12 for tunnel)")
    network.add_argument("--start-elevation", type=float, metavar="METRES", help="height at --from in 3 m steps for slopes and ramps (default 0)")
    network.add_argument("--end-elevation", type=float, metavar="METRES", help="height at --to in 3 m steps for slopes and ramps (default 0)")
    network.add_argument("--zoning", choices=ZONING_SIDES, help="roadside zoning grid sides relative to build direction (default: both)")
    add_preview_arg(network, "report cost and problems without building")
    network.add_argument("--out", type=Path, metavar="FILE", help="with --preview, save a visual preview PNG showing the game's native 3D ghost overlay")
    network.add_argument("--tilt", type=float, metavar="DEGREES", help="camera tilt for --preview --out (default: 90° straight down on ground, 40° angled for bridges/tunnels)")
    network.add_argument("--rotation", type=float, metavar="DEGREES", help="camera heading for --preview --out (default: 0° facing +z on ground, broadside for bridges/tunnels)")
    network.add_argument("--pixels", type=int, default=DEFAULT_PIXELS, help="picture width and height in pixels for --preview --out")

    upgrade = add_command(commands, "upgrade_network", "upgrade or downgrade an existing road or network segment or line", UPGRADE_NETWORK_GUIDE)
    upgrade.add_argument("type", help="the target network's name as the game shows it, for example 'Four-Lane Road'. csai network_types lists them")
    upgrade_target = upgrade.add_mutually_exclusive_group(required=True)
    upgrade_target.add_argument("--segment", type=int, metavar="ID", help="one network segment id to upgrade (from csai find --segments)")
    upgrade_target.add_argument("--line", type=int, metavar="ID", help="line id or any segment id along a continuous line to upgrade together")
    add_point_arg(upgrade_target, "--at", "ground point on the network segment to upgrade")
    upgrade.add_argument("--layer", choices=UPGRADE_LAYERS, help="which layer to hit with --at (default: surface)")
    upgrade.add_argument("--zoning", choices=ZONING_SIDES, help="set roadside zoning grid sides (default: keep current zoning; also works on same road type for ₡0)")
    add_preview_arg(upgrade, "report cost, collisions and demolished buildings without changing anything")
    upgrade.add_argument("--out", type=Path, metavar="FILE", help="with --preview, save a visual preview PNG showing the game's native 3D ghost overlay")
    upgrade.add_argument("--tilt", type=float, metavar="DEGREES", help="camera tilt for --preview --out")
    upgrade.add_argument("--rotation", type=float, metavar="DEGREES", help="camera heading for --preview --out")
    upgrade.add_argument("--pixels", type=int, default=DEFAULT_PIXELS, help="picture width and height in pixels for --preview --out")

    reverse = add_command(commands, "reverse_road", "flip traffic direction on a one-way road, highway or ramp (free)", REVERSE_ROAD_GUIDE)
    reverse_target = reverse.add_mutually_exclusive_group(required=True)
    reverse_target.add_argument("--segment", type=int, metavar="ID", help="one one-way segment id to reverse (from csai find --segments)")
    reverse_target.add_argument("--line", type=int, metavar="ID", help="line id or any segment id along a continuous one-way line to reverse together")
    add_point_arg(reverse_target, "--at", "ground point on the one-way road to reverse")
    reverse.add_argument("--layer", choices=UPGRADE_LAYERS, help="which layer to hit with --at (default: surface)")

    junction_cmd = add_command(commands, "set_junction", "toggle traffic lights or a stop sign at a junction", SET_JUNCTION_GUIDE)
    junction_cmd.add_argument("junction_id", type=int, metavar="ID", help="junction id (from csai find or csai inspect)")
    junction_action = junction_cmd.add_mutually_exclusive_group(required=True)
    junction_action.add_argument("--lights", choices=("on", "off"), help="turn traffic lights on or off at this junction")
    junction_action.add_argument("--stop-sign", choices=("on", "off"), help="place or remove a stop sign on one incoming segment (requires --segment)")
    junction_cmd.add_argument("--segment", type=int, metavar="SEG_ID", help="incoming segment id for --stop-sign")

    priority_cmd = add_command(commands, "priority_road", "enable or disable Priority Road across a named street", PRIORITY_ROAD_GUIDE)
    priority_cmd.add_argument("state", choices=("on", "off"), help="whether to enable or disable Priority Road")
    priority_target = priority_cmd.add_mutually_exclusive_group(required=True)
    priority_target.add_argument("--segment", type=int, metavar="ID", help="any segment id on the named street")
    add_point_arg(priority_target, "--at", "ground point on the named street")
    priority_cmd.add_argument("--layer", choices=UPGRADE_LAYERS, help="which layer to hit with --at (default: surface)")

    menu = add_command(commands, "building_types", "list the buildings in the build menu, unlocked and locked")
    menu.add_argument("name", nargs="?", help="show one building's full description")

    placing = add_command(commands, "place_building", "place one building from the build menu", PLACE_BUILDING_GUIDE)
    placing.add_argument("type", help="the building's name as the game shows it. csai building_types lists them")
    add_point_arg(placing, "--at", "where to place it", required=True)
    placing.add_argument("--rotation", type=float, metavar="DEGREES", help="heading the front faces, for buildings you can rotate")
    add_preview_arg(placing, "report cost and problems without building")

    switch = add_command(commands, "switch_building", "turn a service building on or off", SWITCH_BUILDING_GUIDE)
    switch.add_argument("state", choices=("on", "off"), help="whether to turn the building on or off")
    switch_target = switch.add_mutually_exclusive_group(required=True)
    switch_target.add_argument("--building", type=int, metavar="ID", help="service building id to switch")
    add_point_arg(switch_target, "--at", "ground point on the service building to switch")

    empty = add_command(commands, "empty_building", "start or stop emptying a landfill or cemetery", EMPTY_BUILDING_GUIDE)
    empty.add_argument("action", choices=("start", "stop"), help="whether to start or stop emptying")
    empty_target = empty.add_mutually_exclusive_group(required=True)
    empty_target.add_argument("--building", type=int, metavar="ID", help="landfill or cemetery building id")
    add_point_arg(empty_target, "--at", "ground point on the landfill or cemetery")

    intercity = add_command(commands, "allow_intercity_trains", "allow or block regional intercity trains at a passenger train station", ALLOW_INTERCITY_TRAINS_GUIDE)
    intercity.add_argument("state", choices=("on", "off"), help="whether to allow or block outside intercity trains")
    intercity_target = intercity.add_mutually_exclusive_group(required=True)
    intercity_target.add_argument("--building", type=int, metavar="ID", help="passenger train station building id")
    add_point_arg(intercity_target, "--at", "ground point on the passenger train station")

    relocate = add_command(commands, "relocate_building", "move a service building to a new spot (20%% of build cost)", RELOCATE_BUILDING_GUIDE)
    relocate_target = relocate.add_mutually_exclusive_group(required=True)
    relocate_target.add_argument("--building", type=int, metavar="ID", help="service building id to relocate")
    add_point_arg(relocate_target, "--from", "current ground point of the service building", dest="origin")
    add_point_arg(relocate, "--to", "new ground point to move the building to", dest="destination", required=True)
    relocate.add_argument("--rotation", type=float, metavar="DEGREES", help="heading the front faces, for buildings you can rotate (default: current heading)")
    add_preview_arg(relocate, "report snapped position, cost and problems without moving")

    demolish = add_command(commands, "bulldoze", "remove one road, pipe, power line, track or building", BULLDOZE_GUIDE)
    target = demolish.add_mutually_exclusive_group(required=True)
    add_point_arg(target, "--at", "ground point to bulldoze at")
    target.add_argument("--segment", type=int, metavar="ID", help="network segment id to bulldoze")
    target.add_argument("--building", type=int, metavar="ID", help="building id to bulldoze")
    demolish.add_argument("--layer", choices=BULLDOZE_LAYERS, help="which layer to hit with --at (default: surface)")
    add_preview_arg(demolish, "report what would be bulldozed and its refund without removing it")

    add_command(commands, "zone_types", "list the zone types, unlocked and locked")

    zoning = add_command(commands, "zone", "zone cells with a rectangle or a fill", ZONE_GUIDE)
    zoning.add_argument("type", help="the zone type's name as the game shows it. csai zone_types lists them")
    add_point_arg(zoning, "--from", "where the rectangle starts", dest="start")
    add_point_arg(zoning, "--to", "where the rectangle ends", dest="end")
    add_point_arg(zoning, "--fill", "fill from the cell at this point")

    tile = add_command(commands, "buy_tile", "buy one map tile next to the ones you own", BUY_TILE_GUIDE)
    add_point_arg(tile, "--at", "any ground point inside the tile", required=True)
    add_preview_arg(tile, "report price, terrain, connections and resources without buying")

    tax = add_command(commands, "set_tax", "set the tax rate (1%% to 29%%) for a zone type", SET_TAX_GUIDE)
    tax.add_argument("zone", help="zone name as shown in csai economy, for example 'Low Density Residential Zone'")
    tax.add_argument("rate", type=int, help="integer tax rate percentage from 1 to 29")

    budget = add_command(commands, "set_budget", "set the budget (50%% to 150%%) for a service or transit mode", SET_BUDGET_GUIDE)
    budget.add_argument("service", help="service or transit name as shown in csai economy, for example 'Electricity'")
    budget.add_argument("percent", type=int, help="integer budget percentage from 50 to 150")

    loan_cmd = add_command(commands, "loan", "take an available bank loan or repay an active loan early", LOAN_GUIDE)
    loan_cmd.add_argument("action", choices=("take", "repay"), help="whether to take a loan or repay an active one")
    loan_cmd.add_argument("bank", help="loan slot number (1, 2 or 3) or bank name as shown in csai economy")

    create_line = add_command(commands, "create_transit_line", "create a complete bus, metro or passenger train loop from a list of stops", CREATE_TRANSIT_LINE_GUIDE)
    create_line.add_argument("mode", choices=("bus", "metro", "train"), help="transit mode for the new line")
    create_line.add_argument("--stop", dest="stops", action="append", nargs=2, type=float, metavar=("X", "Z"), required=True,
                             help="stop coordinate (repeat 2+ times in route order; loop closes onto the first stop)")
    create_line.add_argument("--name", help="optional custom line name")
    create_line.add_argument("--color", help="optional line color (#RRGGBB or red, blue, green, orange, yellow, purple, cyan, teal, pink)")
    create_line.add_argument("--budget", type=int, metavar="PERCENT", help="optional per-line vehicle budget percentage from 50 to 500 (default 100)")
    create_line.add_argument("--schedule", choices=("24h", "day", "night", "paused"), default="24h", help="when vehicles run (default: 24h)")
    add_preview_arg(create_line, "verify stop snapping, hop routes, length and target vehicles without creating the line")

    set_line = add_command(commands, "set_transit_line", "adjust a transit line's budget, schedule, name, color or stops", SET_TRANSIT_LINE_GUIDE)
    set_line.add_argument("line_id", type=int, metavar="ID", help="transit line id (from csai transit_lines)")
    set_line.add_argument("--name", help="new custom name for the line")
    set_line.add_argument("--color", help="new color (#RRGGBB or red, blue, green, orange, yellow, purple, cyan, teal, pink)")
    set_line.add_argument("--budget", type=int, metavar="PERCENT", help="per-line vehicle budget percentage from 50 to 500")
    set_line.add_argument("--schedule", choices=("24h", "day", "night", "paused"), help="when vehicles run (24h, day, night or paused)")
    stop_ops = set_line.add_mutually_exclusive_group()
    add_point_arg(stop_ops, "--add-stop", "add a new stop at (X, Z) (use --at-index I to insert before stop I)")
    stop_ops.add_argument("--move-stop", nargs=3, metavar=("INDEX", "X", "Z"), help="move stop INDEX to new coordinates (X, Z)")
    stop_ops.add_argument("--remove-stop", type=int, metavar="INDEX", help="remove stop INDEX (line must keep at least 2 stops)")
    set_line.add_argument("--at-index", type=int, metavar="INDEX", help="with --add-stop, insert before this stop index (default: append at end)")

    del_line = add_command(commands, "delete_transit_line", "delete a bus, metro or passenger train line by id", DELETE_TRANSIT_LINE_GUIDE)
    del_line.add_argument("line_id", type=int, metavar="ID", help="transit line id to delete (from csai transit_lines)")

    paint = add_command(commands, "paint_district", "create or extend a district with a circle, rectangle or brush stroke", PAINT_DISTRICT_GUIDE)
    add_point_arg(paint, "--at", "circle centre in world coordinates (use --radius to size, default 89.2 m)")
    add_point_arg(paint, "--from", "start corner of a rectangle, or start point of a brush stroke (with --radius)", dest="start")
    add_point_arg(paint, "--to", "opposite corner of a rectangle, or end point of a brush stroke (with --radius)", dest="end")
    paint.add_argument("--radius", type=float, metavar="METRES", help="brush radius in metres (36.7 to 500; default 89.2 with --at; turns --from/--to into a brush stroke)")
    paint.add_argument("--district", metavar="ID_OR_NAME", help="extend an existing district instead of creating a new one")
    paint.add_argument("--name", help="optional custom name for the new district")
    paint.add_argument("--overwrite", action="store_true", help="paint over cells already belonging to other districts (default: preserve them)")
    add_preview_arg(paint, "report cells, area, skipped/overwritten cells and clamping without painting")

    erase = add_command(commands, "erase_district", "erase part of a district or delete a whole district", ERASE_DISTRICT_GUIDE)
    erase.add_argument("--district", metavar="ID_OR_NAME", help="district id or name (alone or with --all deletes the whole district; with --at or --from/--to erases only that district inside the shape)")
    erase.add_argument("--all", dest="erase_all", action="store_true", help="delete the entire district specified by --district")
    add_point_arg(erase, "--at", "circle centre to erase in world coordinates (use --radius to size, default 89.2 m)")
    add_point_arg(erase, "--from", "start corner of a rectangle, or start point of a brush stroke (with --radius)", dest="start")
    add_point_arg(erase, "--to", "opposite corner of a rectangle, or end point of a brush stroke (with --radius)", dest="end")
    erase.add_argument("--radius", type=float, metavar="METRES", help="erase brush radius in metres (19.2 to 500; default 89.2 with --at; turns --from/--to into a brush stroke)")
    add_preview_arg(erase, "report cells and affected districts without erasing")

    rename = add_command(commands, "rename_district", "rename an existing district", RENAME_DISTRICT_GUIDE)
    rename.add_argument("district", metavar="ID_OR_NAME", help="district id or current name (from csai districts)")
    rename.add_argument("name", metavar="NEW_NAME", help="new name for the district")

    policy = add_command(commands, "set_policy", "turn a policy on or off city-wide or for one district", SET_POLICY_GUIDE)
    policy.add_argument("policy", metavar="NAME", help="policy name or slug (from csai policies)")
    policy.add_argument("state", choices=("on", "off"), help="whether to turn the policy on or off")
    policy.add_argument("--district", metavar="ID_OR_NAME", help="apply to one district instead of city-wide")

    spec = add_command(commands, "set_specialization", "set or clear an industrial specialization on a district", SET_SPECIALIZATION_GUIDE)
    spec.add_argument("specialization", choices=("farming", "forestry", "oil", "ore", "none"), help="industrial specialization to apply, or 'none' for generic industry")
    spec.add_argument("--district", metavar="ID_OR_NAME", required=True, help="district id or name (industrial specializations apply per-district only)")

    tf = add_command(commands, "terraform", "level, raise, lower, soften or slope terrain, or buy/dispose soil", TERRAFORM_GUIDE)
    tf.add_argument("mode", choices=("level", "raise", "lower", "soften", "slope", "buy_soil", "dispose_soil"), help="terraforming or soil tank operation")
    add_point_arg(tf, "--at", "circle centre in world coordinates (default radius 50 m; not for slope, buy_soil or dispose_soil)")
    add_point_arg(tf, "--from", "start corner of a rectangle, or start point of a brush stroke (with --radius)", dest="start")
    add_point_arg(tf, "--to", "opposite corner of a rectangle, or end point of a brush stroke (with --radius)", dest="end")
    tf.add_argument("--radius", type=float, metavar="METRES", help="brush radius in metres (16 to 250; default 50 with --at; turns --from/--to into a brush stroke)")
    tf.add_argument("--height", type=float, metavar="Y", help="target ground elevation in metres for level (default: ground height at --at or --from)")
    tf.add_argument("--delta", type=float, metavar="METRES", help="height change in metres for raise or lower (0.25 to 100)")
    tf.add_argument("--passes", type=int, metavar="N", help="smoothing passes for soften (1 to 5; default 2)")
    tf.add_argument("--start-height", type=float, metavar="Y1", help="elevation at --from in metres for slope (default: ground height at --from)")
    tf.add_argument("--end-height", type=float, metavar="Y2", help="elevation at --to in metres for slope (default: ground height at --to)")
    tf.add_argument("--force", action="store_true", help="allow terraforming even when overlapping existing buildings or roads")
    add_preview_arg(tf, "report exact cost, soil change, height delta, flood risk and overlapping structures without modifying terrain")

    add_command(commands, "tree_types", "list base-game tree species, costs and map tree count", TREE_TYPES_GUIDE)

    plant = add_command(commands, "plant_trees", "plant one tree or a grove of trees on owned land", PLANT_TREES_GUIDE)
    plant.add_argument("--type", dest="tree_type", metavar="NAME", help="base-game tree name from csai tree_types (default: a standard base-game tree)")
    add_point_arg(plant, "--at", "ground point for one tree, or centre of a circular grove when --radius is passed")
    add_point_arg(plant, "--from", "start corner of a rectangular grove, or start of a brush stroke (with --radius)", dest="start")
    add_point_arg(plant, "--to", "opposite corner of a rectangular grove, or end of a brush stroke (with --radius)", dest="end")
    plant.add_argument("--radius", type=float, metavar="METRES", help="grove radius in metres (8 to 300; turns --at into a circular grove and --from/--to into a brush stroke)")
    plant.add_argument("--spacing", type=float, metavar="METRES", help="spacing between trees in a grove in metres (6 to 50; default 14)")
    add_preview_arg(plant, "report tree count, cost, skipped spots and fertile land overlap without planting")

    rem = add_command(commands, "remove_trees", "remove trees in a circle, rectangle or brush stroke", REMOVE_TREES_GUIDE)
    add_point_arg(rem, "--at", "circle centre in world coordinates (default radius 40 m)")
    add_point_arg(rem, "--from", "start corner of a rectangle, or start of a brush stroke (with --radius)", dest="start")
    add_point_arg(rem, "--to", "opposite corner of a rectangle, or end of a brush stroke (with --radius)", dest="end")
    rem.add_argument("--radius", type=float, metavar="METRES", help="brush radius in metres (4 to 300; default 40 with --at; turns --from/--to into a brush stroke)")
    rem.add_argument("--type", dest="tree_type", metavar="NAME", help="optional tree species filter (only remove trees matching this name)")
    add_preview_arg(rem, "report how many trees would be removed without changing the map")


def validate_arguments(parser: argparse.ArgumentParser, arguments: argparse.Namespace) -> None:
    if arguments.command == "zone":
        if bool(arguments.fill) == bool(arguments.start or arguments.end):
            parser.error("zone takes either --from and --to, or --fill")
        if not arguments.fill and not (arguments.start and arguments.end):
            parser.error("a rectangle needs both --from and --to")
    if arguments.command in ("bulldoze", "inspect", "upgrade_network", "reverse_road", "priority_road") and arguments.layer and not arguments.at:
        parser.error("--layer can only be used with --at")
    if arguments.command == "set_junction":
        if arguments.stop_sign is not None and arguments.segment is None:
            parser.error("--stop-sign requires --segment SEG_ID")
        if arguments.segment is not None and arguments.stop_sign is None:
            parser.error("--segment can only be used with --stop-sign")
    if arguments.command == "look":
        if arguments.tab and not arguments.view:
            parser.error("--tab can only be used with --view")
        has_target = (
            arguments.target_segment is not None
            or arguments.target_building is not None
            or arguments.target_at is not None
        )
        if has_target:
            norm_view = (arguments.view or "").strip().lower().replace(" ", "_").replace("-", "_")
            if norm_view != "traffic_routes":
                parser.error("--target-segment, --target-building and --target-at can only be used with --view traffic_routes")
            if arguments.tab:
                norm_tab = arguments.tab.strip().lower().replace(" ", "_").replace("-", "_")
                if norm_tab != "routes":
                    parser.error("route targets require the 'routes' tab on --view traffic_routes")
    if arguments.command == "info" and arguments.guide and not arguments.view:
        parser.error("--guide requires a view name")
    if arguments.command == "build_network":
        if arguments.elevation is not None and (arguments.start_elevation is not None or arguments.end_elevation is not None):
            parser.error("--elevation cannot be combined with --start-elevation or --end-elevation")
        if arguments.out is not None and not arguments.preview:
            parser.error("--out can only be used with --preview")
        if (arguments.tilt is not None or arguments.rotation is not None) and arguments.out is None:
            parser.error("--tilt and --rotation can only be used with --preview --out")
    if arguments.command == "upgrade_network":
        if arguments.out is not None and not arguments.preview:
            parser.error("--out can only be used with --preview")
        if (arguments.tilt is not None or arguments.rotation is not None) and arguments.out is None:
            parser.error("--tilt and --rotation can only be used with --preview --out")
    if arguments.command == "set_transit_line":
        if arguments.at_index is not None and arguments.add_stop is None:
            parser.error("--at-index can only be used with --add-stop")
        if arguments.move_stop is not None:
            try:
                int(arguments.move_stop[0])
                float(arguments.move_stop[1])
                float(arguments.move_stop[2])
            except ValueError:
                parser.error("--move-stop takes INDEX X Z (integer index followed by two coordinates)")
        has_change = any((
            arguments.name is not None,
            arguments.color is not None,
            arguments.budget is not None,
            arguments.schedule is not None,
            arguments.add_stop is not None,
            arguments.move_stop is not None,
            arguments.remove_stop is not None,
        ))
        if not has_change:
            parser.error("specify at least one change (--name, --color, --budget, --schedule, --add-stop, --move-stop or --remove-stop)")
    if arguments.command == "paint_district":
        has_at = arguments.at is not None
        has_endpoints = arguments.start is not None or arguments.end is not None
        if has_at == has_endpoints:
            parser.error("paint_district takes either --at X Z, or --from X Z --to X Z")
        if has_endpoints and not (arguments.start is not None and arguments.end is not None):
            parser.error("painting a rectangle or stroke requires both --from and --to")
        if arguments.district and arguments.name:
            parser.error("--name can only be used when creating a new district (use csai rename_district to rename an existing one)")
        if arguments.radius is not None and (arguments.radius < 36.7 or arguments.radius > 500.0):
            parser.error("--radius must be between 36.7 and 500 metres")
        if has_endpoints and arguments.radius is None:
            if abs(arguments.end[0] - arguments.start[0]) < 40.0 or abs(arguments.end[1] - arguments.start[1]) < 40.0:
                parser.error("a district rectangle must be at least 40 m wide on both axes")
    if arguments.command == "erase_district":
        has_at = arguments.at is not None
        has_endpoints = arguments.start is not None or arguments.end is not None
        has_geom = has_at or has_endpoints
        if has_at and has_endpoints:
            parser.error("erase_district cannot combine --at with --from/--to")
        if has_endpoints and not (arguments.start is not None and arguments.end is not None):
            parser.error("erasing a rectangle or stroke requires both --from and --to")
        if arguments.erase_all:
            if not arguments.district:
                parser.error("--all requires --district ID_OR_NAME")
            if has_geom:
                parser.error("--all cannot be combined with --at or --from/--to")
            if arguments.radius is not None:
                parser.error("--radius cannot be used with --all")
        elif not has_geom:
            if not arguments.district:
                parser.error("erase_district requires --district ID_OR_NAME (to delete a whole district) or geometry (--at X Z, or --from X Z --to X Z)")
            if arguments.radius is not None:
                parser.error("--radius requires --at or --from/--to")
        if arguments.radius is not None and (arguments.radius < 19.2 or arguments.radius > 500.0):
            parser.error("--radius must be between 19.2 and 500 metres")
    if arguments.command == "rename_district" and not arguments.name.strip():
        parser.error("NEW_NAME cannot be empty")
    if arguments.command == "terrain":
        has_at = arguments.at is not None
        has_line = arguments.start is not None or arguments.end is not None
        has_area = arguments.centre is not None
        if sum((has_at, has_line, has_area)) != 1:
            parser.error("terrain takes one geometry: --at X Z, --from X Z --to X Z, or --centre X Z [--width METRES]")
        if has_line and not (arguments.start is not None and arguments.end is not None):
            parser.error("a terrain line profile requires both --from and --to")
        if arguments.width is not None:
            if not has_area:
                parser.error("--width can only be used with --centre")
            if arguments.width < 16.0 or arguments.width > 1920.0:
                parser.error("--width must be between 16 and 1920 metres")
    if arguments.command == "terraform":
        mode = arguments.mode
        has_at = arguments.at is not None
        has_endpoints = arguments.start is not None or arguments.end is not None
        if mode in ("buy_soil", "dispose_soil"):
            if has_at or has_endpoints or arguments.radius is not None:
                parser.error(f"{mode} does not take geometry arguments (--at, --from, --to or --radius)")
            if (
                arguments.height is not None
                or arguments.delta is not None
                or arguments.passes is not None
                or arguments.start_height is not None
                or arguments.end_height is not None
                or arguments.force
            ):
                parser.error(f"{mode} does not take --height, --delta, --passes, --start-height, --end-height or --force")
        else:
            if mode == "slope":
                if has_at:
                    parser.error("slope requires --from X Z --to X Z (cannot use --at)")
                if not (arguments.start is not None and arguments.end is not None):
                    parser.error("slope requires both --from X Z and --to X Z")
            else:
                if has_at == has_endpoints:
                    parser.error(f"{mode} takes either --at X Z, or --from X Z --to X Z")
                if has_endpoints and not (arguments.start is not None and arguments.end is not None):
                    parser.error("a terraform rectangle or stroke requires both --from and --to")
            if arguments.radius is not None and (arguments.radius < 16.0 or arguments.radius > 250.0):
                parser.error("--radius must be between 16 and 250 metres")
            if has_endpoints and arguments.radius is None:
                dx = abs(arguments.end[0] - arguments.start[0])
                dz = abs(arguments.end[1] - arguments.start[1])
                if dx < 16.0 or dz < 16.0 or dx > 500.0 or dz > 500.0:
                    parser.error("a terraform rectangle must be between 16 and 500 m on both axes (use --radius for a brush stroke)")
            if arguments.height is not None and mode != "level":
                parser.error("--height can only be used with level")
            if mode in ("raise", "lower"):
                if arguments.delta is None:
                    parser.error(f"{mode} requires --delta METRES (0.25 to 100)")
                if arguments.delta < 0.25 or arguments.delta > 100.0:
                    parser.error("--delta must be between 0.25 and 100 metres")
            elif arguments.delta is not None:
                parser.error("--delta can only be used with raise or lower")
            if arguments.passes is not None:
                if mode != "soften":
                    parser.error("--passes can only be used with soften")
                if arguments.passes < 1 or arguments.passes > 5:
                    parser.error("--passes must be between 1 and 5")
            if (arguments.start_height is not None or arguments.end_height is not None) and mode != "slope":
                parser.error("--start-height and --end-height can only be used with slope")
    if arguments.command == "plant_trees":
        has_at = arguments.at is not None
        has_endpoints = arguments.start is not None or arguments.end is not None
        if has_at == has_endpoints:
            parser.error("plant_trees takes either --at X Z, or --from X Z --to X Z")
        if has_endpoints and not (arguments.start is not None and arguments.end is not None):
            parser.error("planting a rectangular grove or brush stroke requires both --from and --to")
        if arguments.radius is not None and (arguments.radius < 8.0 or arguments.radius > 300.0):
            parser.error("--radius must be between 8 and 300 metres")
        if has_at and arguments.radius is None and arguments.spacing is not None:
            parser.error("--spacing can only be used with a grove (--at with --radius, or --from/--to)")
        if arguments.spacing is not None and (arguments.spacing < 6.0 or arguments.spacing > 50.0):
            parser.error("--spacing must be between 6 and 50 metres")
        if has_endpoints and arguments.radius is None:
            dx = abs(arguments.end[0] - arguments.start[0])
            dz = abs(arguments.end[1] - arguments.start[1])
            if dx < 4.0 or dz < 4.0 or dx > 500.0 or dz > 500.0:
                parser.error("a tree planting rectangle must be between 4 and 500 m on both axes (use --radius for a brush stroke)")
    if arguments.command == "remove_trees":
        has_at = arguments.at is not None
        has_endpoints = arguments.start is not None or arguments.end is not None
        if has_at == has_endpoints:
            parser.error("remove_trees takes either --at X Z, or --from X Z --to X Z")
        if has_endpoints and not (arguments.start is not None and arguments.end is not None):
            parser.error("removing trees in a rectangle or brush stroke requires both --from and --to")
        if arguments.radius is not None and (arguments.radius < 4.0 or arguments.radius > 300.0):
            parser.error("--radius must be between 4 and 300 metres")
        if has_endpoints and arguments.radius is None:
            dx = abs(arguments.end[0] - arguments.start[0])
            dz = abs(arguments.end[1] - arguments.start[1])
            if dx < 4.0 or dz < 4.0 or dx > 500.0 or dz > 500.0:
                parser.error("a tree removal rectangle must be between 4 and 500 m on both axes (use --radius for a brush stroke)")


def add_command(commands, name: str, help: str, description: str | None = None) -> argparse.ArgumentParser:
    options = {"help": help}
    if description is not None:
        options["description"] = description
        if "\n" in description:
            options["formatter_class"] = argparse.RawDescriptionHelpFormatter
    return commands.add_parser(name, **options)


def add_area_args(
    command: argparse.ArgumentParser,
    centre_default: list[float] | None = (0.0, 0.0),
    centre_help: str = "centre of the area",
    width_help: str = "width of the square area, in metres",
) -> None:
    default = list(centre_default) if centre_default is not None else None
    add_point_arg(command, "--centre", centre_help, default=default)
    command.add_argument("--width", type=float, default=DEFAULT_AREA_WIDTH, metavar="METRES", help=width_help)


def add_point_arg(target, flag: str, help: str, **extra) -> None:
    target.add_argument(flag, nargs=2, type=float, metavar=("X", "Z"), help=help, **extra)


def add_preview_arg(command: argparse.ArgumentParser, help: str) -> None:
    command.add_argument("--preview", action="store_true", help=help)


FIND_GUIDE = """\
List the roads, pipes, power lines, tracks and junctions in a square area of
the map. It takes the same --centre and --width as csai look, so you can list
exactly what a picture shows.

lines (the default)
  Pieces of the same network that simply continue into each other are joined
  into one line. A line ends wherever three or more pieces meet, the network
  ends, or its type, level, direction or lane count changes. A line is
  followed to its real ends even outside the area, so the same line has the
  same id and length in every search.
  id         the id of the line's lowest-numbered segment
  type       the game's name for it
  level      ground, elevated, bridge, slope or tunnel (with height in metres when above or below ground)
  direction  one-way or two-way; - for networks without traffic lanes
  lanes      traffic lanes in both directions together
  ends       its two end junctions. On a one-way line, A → B means traffic
             moves from A to B; on a two-way line they're joined by —.
             … means the line goes on further than this list follows it.
  length     along the line, in metres

segments (--segments)
  Every piece separately, with its own id, in the same columns. Use these ids
  when you need to act on one piece of a longer line.

junctions
  Every junction named in the ends column, with its position, elevation above
  or below terrain, and how many pieces of network meet there. A junction where
  a line simply continues is inside the line and not listed; --segments lists
  every junction.

Anything touching the area is listed, owned or not. At most 30 entries are
shown, nearest the centre first; the output says how many more there are."""


BUILDINGS_GUIDE = """\
List placed service buildings across the city (or inside a square area), or
pass --zoned to list growable residential, commercial, industrial and office
buildings.

Each row gives the building's id (ready to pass to csai inspect --building,
csai switch_building, csai empty_building, csai relocate_building or
csai bulldoze --building), its name/type, service or zone, position, street
and current state.

Filters (all optional and case-insensitive substrings):
  --zoned            list zoned growable buildings instead of service buildings
  --service NAME     match service or zone (e.g. electricity, water, garbage,
                     health, education, residential, commercial, industrial)
  --type NAME        match building type, name or state (e.g. wind, landfill,
                     school, off, abandoned)
  --centre X Z       only list buildings in the square area around (X, Z)
  --width METRES     width of the area when --centre is given (default 1920 m)
  --offset N         skip the first N matching buildings to view the next page

At most 30 buildings are shown at once (matching csai find and csai zones).
When more match, the output prints a count breakdown by service or zone so you
can narrow with --service, --type or --centre/--width, or continue with
--offset. With --zoned, pass --centre/--width for a specific neighborhood (or
filter city-wide with --type abandoned).

Examples:
  csai buildings
  csai buildings --service water
  csai buildings --type landfill
  csai buildings --centre 700 120 --width 300
  csai buildings --zoned --centre 700 120 --width 200
  csai buildings --zoned --type abandoned"""


ZONES_GUIDE = """\
List the zone blocks in a square area of the map. It takes the same --centre
and --width as csai look; csai look --zones shows the same cells as a picture.

Roads that allow zoning have blocks of cells along their sides. A cell is an
8 m square. A block is up to 8 cells along the road and 4 cells deep.

  id              the block's id
  road            the road segment it belongs to (an id from csai find --segments)
  first cell      the centre of the block's first cell: the one at the start
                  of the block, next to the road
  along           the direction the block runs along the road, as a heading
                  (0 is +z, 90 is +x, 180 is -z, 270 is -x)
  outward         the direction away from the road
  cells           one group of 4 cells for each step of 8 m along the road,
                  in order. Within a group the first cell is next to the road
                  and the last is 24 m further out.
  with buildings  how many of its cells have a building on them

Each cell is a letter for its zone type (csai zone_types lists them), . for
unzoned, or - where the block has no cell the game lets you zone. A - can be
a place where something else stands or where another block's cell takes the
spot.

Anything touching the area is listed, owned or not, and each block is listed
whole. At most 30 blocks are shown, nearest the centre first."""


ZONE_GUIDE = """\
Zone cells the way the game's zoning tool does: with a rectangle, like
dragging the mouse, or with a fill, like the fill click. csai zones lists the
cells and csai look --zones shows them.

--from X Z --to X Z
  The start snaps to the centre of the nearest cell. The rectangle follows
  that cell's grid in whole cells, to the cell nearest --to, and every cell
  whose centre falls inside it is zoned, whichever block it belongs to.
--fill X Z
  Starting from the cell under the point, it zones the connected cells that
  have the same zone as that cell, on grids lined up with it, up to 256 m
  away along the grid. When the start cell has no building, cells with
  buildings are left out.

The game only changes cells that are unzoned, unless the type is De-Zone. To
change a cell from one zone type to another, zone it as De-Zone first.

The output gives where the zoning started and how many cells changed.

Examples:
  csai zone "<a zone type>" --from 100 -300 --to 140 -260
  csai zone "<a zone type>" --fill 100 -300"""


PROBLEMS_GUIDE = """\
List the problems the game marks with icons over buildings, road segments and
junctions, in the game's own words, grouped by problem and then by street.
Something that isn't on a street is grouped under its own name instead, such
as the name of the building or network. Each problem has one of the game's
three severities: normal, major or fatal.

After every other csai command, problems that appeared or cleared since your
previous command are listed at the end of its output."""


PLACE_BUILDING_GUIDE = """\
Place one building from the build menu, or check it first with --preview.
csai building_types lists the buildings and how each one is placed.

--at X Z
  The point on the ground where you want it, like the point under the mouse.
  How the game uses that point depends on the building:
  - next to a road: it snaps onto the zone grid beside a road near the point
    and faces the road
  - on a shore: it moves onto the shore near the point and lines up with it
  - anything else stays where you put it
--rotation DEGREES
  The direction the building's front faces, as a heading: 0 is +z, 90 is +x,
  180 is -z, 270 is -x. Only for buildings the game lets you rotate; for the
  rest the game sets the direction. A building that snaps onto a shore lines
  up with the shore instead. Default 0.

The output gives the final position, the direction the front faces, the cost,
and any placement estimate or warning the game shows (such as estimated MW for
a Wind Turbine, water intake for a Water Pumping Station, or shoreline advice).
If the game refuses, it gives the game's own reason.

Like a player's build, it demolishes ordinary buildings in its way, such as
houses, shops and factories that grew on zones; the output lists them. Anything
else in its way makes the game refuse, and the output names what is in the
way.

Example:
  csai place_building "<a building>" --at 100 -300 --preview"""


BULLDOZE_GUIDE = """\
Remove one road, pipe, power line, track or building, or check what would be
removed first with --preview.

Choose the target in one of three ways:
  --at X Z       the object on top at that ground point, from straight above.
                 Ignores trees and props.
  --segment ID   a specific network segment (an id from csai find --segments
                 or a collision message)
  --building ID  a specific building (an id from csai place_building,
                 csai problems or a collision message)

--layer LAYER (with --at only)
  surface   roads, power lines, bridges and buildings (the default)
  pipes     underground water and sewage pipes only
  tunnels   underground road, rail and metro tunnels only

The output names what was hit, its id, position and refund (75% of build cost
if built recently, otherwise ₡0). If the game refuses, it gives the game's own
reason.

Examples:
  csai bulldoze --at 420 -180 --preview
  csai bulldoze --at 200 -100 --layer pipes
  csai bulldoze --segment 412
  csai bulldoze --building 812"""


BUILD_NETWORK_GUIDE = """\
Build one straight or curved piece of road, pipe, power line or other network
between two points, on the ground, elevated as a bridge, sloped as a ramp, or
underground as a tunnel. Check it first with --preview.

--bend X Z (optional)
  Builds a curved piece, like the game's Curved road tool. The point is the
  tangent corner where the start and end headings meet — the road curves
  smoothly inside the corner and does not pass through (X, Z) itself. For
  example, --from 0 0 --bend 100 0 --to 100 100 draws a smooth 90° bend.

--elevation METRES (optional)
  Builds flat at one height above or below terrain, in 3 m steps. Most paved
  roads, highways, rail and metro allow -36 m to +60 m; tunnels start at -12 m
  (nothing between -12 m and 0 m). Gravel roads allow 0 m to +60 m, paths allow
  -36 m to +24 m, power lines 0 m to +24 m, and water pipes stay at 0 m.

--start-elevation METRES / --end-elevation METRES (optional)
  Builds a ramp, slope or tunnel entrance between two heights (either omitted
  end defaults to 0 m). Cannot be combined with --elevation.

--zoning both|left|right|none (optional, zoneable roads only)
  Controls which sides of the road receive zoning cells (default: both). Left
  and right are relative to the build direction from --from toward --to. Use
  --zoning none for arterial roads where you do not want roadside buildings.

--preview --out FILE.png (optional)
  Saves a screenshot showing the game's own native 3D ghost preview (blue when
  valid on the surface, green in underground or utility views, red when blocked,
  orange for demolished buildings), auto-framed around the planned network. Flat
  ground builds default to a straight-down 90° view with a coordinate grid;
  bridges, ramps and tunnels default to a 40° side-on 3D view (and switch to
  the underground view for tunnels). Override the camera with --tilt and
  --rotation if needed. Plain --preview without --out stays fast and text-only.

Each end snaps the way a player's click does:
  - a point on an existing junction joins that junction (and matches its height)
  - a point on an existing road joins that road, splitting it into two
  - a point at the edge of the map becomes an outside connection
  - anywhere else, the end stays where you put it
The output gives each end's final position and elevation, says what it joined,
and notes when it snapped from what you gave.

Only the two ends join other networks. A piece that crosses another road at
the same height is refused, the same as in the game; raise one end or both
(for example +12 m) to cross over as an overpass, or lower to -12 m to tunnel
underneath.

Like a player's build, it demolishes ordinary buildings in its way, such as
houses, shops and factories that grew on zones; the output lists them. Anything
else in its way makes the game refuse, and the output names what is in the
way.

The game checks every build. If it refuses, the output gives the game's own
reason, such as a steep slope, sharp bend or collision.

Examples:
  csai build_network "Two-Lane Road" --from 100 -300 --to 300 -300 --preview
  csai build_network "Two-Lane Road" --from 700 56 --bend 700 -80 --to 850 -80 --preview
  csai build_network "Two-Lane Road" --from 640 120 --to 760 120 --elevation 12 --preview
  csai build_network "Two-Lane Road" --from 700 56 --to 700 -40 --start-elevation 0 --end-elevation 12 --preview"""


UPGRADE_NETWORK_GUIDE = """\
Upgrade or downgrade an existing road or network segment (or a whole continuous
line) to another compatible type, like the game's Upgrade road tool. Check it
first with --preview (or --preview --out FILE.png for a visual preview).

Choose the target in one of three ways:
  --segment ID   upgrade one specific segment (an id from csai find --segments)
  --line ID      upgrade every segment along a continuous line (an id from
                 csai find). When upgrading a two-way line to a one-way road,
                 all segments are oriented in one consistent end-to-end flow.
  --at X Z       upgrade the segment at that ground point (use --layer tunnels
                 for underground road or rail tunnels)

Elevation, bridges and tunnels are preserved automatically. Upgrading charges
only the positive cost difference (downgrades cost ₡0). Widening a road may
demolish roadside zoned buildings, which are listed in the output. Upgrading
allocates new segment ids, which the output reports.

--zoning both|left|right|none (optional, zoneable roads only)
  Changes which sides of the road have zoning cells (otherwise existing zoning
  sides are preserved). You can also pass the road's current type with --zoning
  to toggle zoning on or off in place for ₡0.

Examples:
  csai upgrade_network "Four-Lane Road" --line 1684 --preview
  csai upgrade_network "Four-Lane Road" --line 1684 --preview --out widen.png
  csai upgrade_network "Two-Lane One-Way Road" --segment 1684
  csai upgrade_network "Two-Lane Road" --at 700 88 --layer surface --preview"""


REVERSE_ROAD_GUIDE = """\
Flip traffic direction on a one-way road, highway or ramp for free (₡0), like
right-clicking with the game's Upgrade road tool.

Choose the target in one of three ways:
  --segment ID   reverse one specific segment (an id from csai find --segments)
  --line ID      reverse every segment along a continuous one-way line (an id
                 from csai find)
  --at X Z       reverse the segment at that ground point (use --layer tunnels
                 for underground one-way tunnels)

Elevation, street name and stop signs are preserved. Symmetric two-way roads
and out-of-area highways are refused. Reversing allocates new segment ids,
which the output reports along with the new traffic direction.

Examples:
  csai reverse_road --line 6010
  csai reverse_road --segment 32616
  csai reverse_road --at 740 -100"""


SET_JUNCTION_GUIDE = """\
Toggle traffic lights or a per-leg stop sign at an intersection, matching the
game's Traffic Routes -> Junctions tab.

  --lights on|off
      Turn traffic lights on or off at the junction (roads only; refused on
      road-rail crossings and pedestrian-free highway forks).
  --stop-sign on|off --segment SEG_ID
      Place or remove a stop sign on one incoming road (or yield sign on a
      train/metro track) entering this junction. Traffic lights must be off
      first before toggling stop signs.

Use csai inspect --junction ID first to see each leg's segment id, direction,
and current traffic light / stop sign state.

Examples:
  csai inspect --junction 14560
  csai set_junction 14560 --lights on
  csai set_junction 14560 --lights off
  csai set_junction 14560 --stop-sign on --segment 21786"""


PRIORITY_ROAD_GUIDE = """\
Enable or disable Priority Road across a whole named street, matching the
Priority Road toggle in the road info panel and Traffic Routes -> Adjust Roads.

Enabling Priority Road places stop signs on every intersecting side road along
that named street; disabling clears them. Note that in Cities: Skylines,
Priority Road does NOT automatically remove traffic lights — if any junctions
along the street still have traffic lights on, the output lists them so you can
turn them off with csai set_junction ID --lights off.

Examples:
  csai priority_road on --segment 1684
  csai priority_road off --at 700 208"""


LOOK_GUIDE = """\
Save a square picture of part of the map as a PNG, then open it to look at it.

Choose what the picture shows:
  --centre X Z     the ground point in the middle of the picture
  --width METRES   how much ground fits across the picture at that point.
                   One map tile is 1920 m; around 200 m shows a junction and
                   the buildings next to it.
  --tilt DEGREES   90 looks straight down (the default). Lower values tip the
                   camera toward the horizon, the way a player tilts it.
  --rotation DEGREES
                   the way the camera faces: 0 faces +z (the default),
                   90 faces +x, 180 faces -z, 270 faces -x.
  --zones          the zone grid, the way the game draws it while the
                   zoning tool is open
  --view NAME      one of the game's info views, such as electricity, water,
                   traffic, pollution or health. csai info lists every view
                   and whether it is unlocked.
  --tab TAB        sub-tab for a tabbed --view (for example deathcare on
                   health, or high_school on education)
  --target-segment ID | --target-building ID | --target-at X Z
                   with --view traffic_routes, select a road segment or
                   building to trace colored origin-to-destination route arrows
                   passing through it (automatically selects the 'routes' tab)
Pictures with --zones or --view carry a legend strip below the map when the
view has one.

Straight-down pictures facing +z have up = +z and right = +x, and carry a grid
labelled with world coordinates, so you can read positions off them. Any other
angle has no grid, because perspective makes distances uneven.

Examples:
  csai look --centre 0 0 --width 1920
  csai look --centre 400 -150 --width 200
  csai look --centre 400 -150 --width 600 --view electricity
  csai look --centre 400 -150 --width 800 --view traffic_routes --target-segment 1684
  csai look --centre 400 -150 --width 300 --tilt 40 --rotation 90"""


INFO_GUIDE = """\
List the game's info views or print the summary numbers on one info view's
panel.

Without a view name, this lists every info view, whether it is unlocked,
whether its panel has summary numbers, and any sub-tabs it supports.

With a view name (slug or game title, case-insensitive), this prints that
view's panel numbers in the game's own words. Pass --guide to also print the
game's built-in advisor explanation of how that view and system work.

Examples:
  csai info
  csai info electricity
  csai info garbage --guide"""


BUY_TILE_GUIDE = """\
Buy one map tile next to the tiles you already own, or inspect it first with
--preview. csai map shows all 25 tiles, their world-coordinate borders, and
which ones you can buy now.

--at X Z
  Any ground point inside the tile you want to buy or inspect.

Both --preview and a real purchase report what the game shows on the tile
panel: price, buildable land percentage, water availability, outside
connections (highway, train, ship, plane), and natural resources (fertile land,
forestry, oil, ore). If the tile cannot be bought yet, the output gives the
reason.

Examples:
  csai buy_tile --at 1920 0 --preview
  csai buy_tile --at 1920 0"""


ECONOMY_GUIDE = """\
Print the game's Economy panel: current balance, weekly cashflow, weekly income
and expenses by category, tax rates, service and transit budgets, and bank
loans.

By default this shows the Overview totals plus Taxes, Budgets and Loans. Pass
--details to also print the deeper sub-tab breakdowns (Residential and
Commercial by level, Citizen vs Tourist spending, Industrial specializations,
Office by level, Public Transport profit by mode, Tourism and Road Tolls).

All income and expense figures are rolling weekly rates (₡/week) shown to two
decimal places, matching the Economy panel. They only update while game time
runs, so changes made while paused (including tax, budget or loan changes)
remain reflected at the prior rolling rate until time advances."""


SET_TAX_GUIDE = """\
Set the tax rate for one zone type, from 1% to 29%. Use the zone names shown in
the Taxes table of csai economy (case-insensitive).

Examples:
  csai set_tax "Low Density Residential Zone" 12
  csai set_tax "Industrial Zone" 10"""


SET_BUDGET_GUIDE = """\
Set the funding percentage for one service or public transport mode, from 50%
to 150%. Use the service names shown in the Budgets table of csai economy
(case-insensitive). Sets both day and night sliders together.

Examples:
  csai set_budget "Electricity" 110
  csai set_budget "Water & Sewage" 85"""


LOAN_GUIDE = """\
Take an available bank loan or repay an active loan early. csai economy lists
the three banks, their slot numbers, terms, remaining payoff and whether each
slot is unlocked.

Repaying early charges only the remaining balance shown in csai economy,
without unpaid future interest.

Examples:
  csai loan take 1
  csai loan take "Silver Sunset Bank"
  csai loan repay 1"""


INSPECT_GUIDE = """\
Read the info window for one building, road/network segment, junction, transit
line or district, the same details a player sees when clicking it in the game.

Choose the target in one of six ways:
  --at X Z       the object on top at that ground point, from straight above.
                 Ignores trees and props.
  --building ID  a specific building (an id from csai place_building,
                 csai buildings, csai problems or a collision message)
  --segment ID   a specific network segment (an id from csai find --segments
                 or a collision message)
  --junction ID  a specific junction (an id from csai find or csai inspect
                 --segment), showing traffic lights, stop signs and each leg
  --line ID      a specific public transit line (an id from csai transit_lines),
                 showing stops, hop lengths, vehicles, ridership and problems
  --district ID_OR_NAME
                 a specific district by id or name (from csai districts),
                 showing area, bounds, specialization, policies and stats

--layer LAYER (with --at only)
  surface   roads, power lines, bridges and buildings (the default)
  pipes     underground water and sewage pipes only
  tunnels   underground road, rail and metro tunnels only

Examples:
  csai inspect --building 124
  csai inspect --at 240 -320
  csai inspect --segment 412
  csai inspect --junction 14560
  csai inspect --line 1
  csai inspect --district "Oak Hills" """.rstrip()


TRANSIT_LINES_GUIDE = """\
List active Bus, Metro and Passenger Train lines in the city, matching the
game's Public Transport Lines Overview panel.

Reports each line's id, name, mode, status, schedule (24h, day, night or
paused), stop count, route length, active vs target vehicles, per-line budget,
weekly passengers, car trips saved percentage, and color.

Use --mode bus|metro|train to filter to one mode, or csai inspect --line ID
for a line's full stop-by-stop breakdown.

Examples:
  csai transit_lines
  csai transit_lines --mode bus
  csai inspect --line 1"""


CREATE_TRANSIT_LINE_GUIDE = """\
Create a complete Bus, Metro or Passenger Train loop in one atomic command.

Every transit line in Cities: Skylines must be a closed loop returning to stop 0.
Pass two or more stops in travel order with repeated --stop X Z flags:
  - For a ring route (A -> B -> C -> A), list A, B, C and the closing leg back
    to stop 0 is added automatically (repeating stop 0 at the end is also ok).
  - For an out-and-back corridor (A -> B -> C -> B -> A), list the return stops
    in order (for example opposite-side bus stops or intermediate stations).

How stops snap:
  bus    snaps laterally to the closer sidewalk (choosing travel direction) and
         longitudinally to the road segment midpoint (one stop per side per
         segment). Requires an active Bus Depot on the road network to spawn
         buses.
  metro  snaps to the Metro Station building at or near (X, Z) and picks the
         underground/surface track platform automatically.
  train  snaps to the Passenger Train Station building at or near (X, Z) and
         picks an open platform automatically.

Every hop is path-verified synchronously. If any stop cannot snap or any hop
has no valid road/track path, nothing is created and the failing hop is
reported. Use --preview to check snapped positions, hop lengths and target
vehicle count before creating.

Examples:
  csai create_transit_line bus --stop 420 310 --stop 700 115 --stop 160 208 --name "Elm Crosstown" --preview
  csai create_transit_line metro --stop 400 200 --stop 800 200 --color green
  csai create_transit_line train --stop 140 -180 --stop 700 -180 --budget 120 --schedule 24h"""


SET_TRANSIT_LINE_GUIDE = """\
Modify an existing Bus, Metro or Passenger Train line's settings or stops.

Line settings (may be combined):
  --budget PERCENT       per-line vehicle count modifier (50% to 500%)
  --schedule MODE        24h, day, night or paused
  --name NAME            custom display name
  --color COLOR          #RRGGBB or named color (red, blue, green, orange, etc.)

Stop edits (at most one per call; path-verified with automatic rollback if
the edited route has no valid path):
  --add-stop X Z         insert a new stop (default: append before closing to
                         stop 0; pass --at-index I to insert before stop I)
  --move-stop I X Z      move stop I to new coordinates (X, Z)
  --remove-stop I        remove stop I (refused if line has only 2 stops)

Examples:
  csai set_transit_line 124 --budget 150 --schedule 24h
  csai set_transit_line 124 --name "Downtown Loop" --color teal
  csai set_transit_line 124 --add-stop 556 300 --at-index 1
  csai set_transit_line 124 --move-stop 2 200 208
  csai set_transit_line 124 --remove-stop 1"""


DELETE_TRANSIT_LINE_GUIDE = """\
Delete a Bus, Metro or Passenger Train line by its line id (from
csai transit_lines), releasing all of its stops and returning vehicles to
their depot or stations.

Examples:
  csai delete_transit_line 124"""


SWITCH_BUILDING_GUIDE = """\
Turn one player-placed service building on or off, the same as the On/Off
checkbox in its info window. Turning a building off drops its weekly upkeep
to ₡0 and stops it from operating.

Choose the building by id or ground point:
  --building ID  a specific service building id
  --at X Z       the service building at that ground point

Examples:
  csai switch_building off --building 41189
  csai switch_building on --at 680 680"""


EMPTY_BUILDING_GUIDE = """\
Start or stop emptying a Landfill Site or Cemetery, the same as the Empty
button in its info window. Emptying sends its stored garbage or deceased to
another active, non-full facility (such as another landfill, incineration
plant, cemetery or crematorium), and is required before bulldozing or
relocating a non-empty landfill or cemetery.

Choose the building by id or ground point:
  --building ID  a specific landfill or cemetery id
  --at X Z       the landfill or cemetery at that ground point

Examples:
  csai empty_building start --building 512
  csai empty_building stop --building 512"""


ALLOW_INTERCITY_TRAINS_GUIDE = """\
Allow or block outside regional intercity trains at a Passenger Train Station,
matching the 'Allow Intercity Trains' checkbox in the station's info window.

Every Passenger Train Station starts with intercity trains allowed. Turning
intercity trains off on inner-city commuter stations keeps regional trains from
outside connections at designated gateway terminals instead of clogging local
commuter rail.

Choose the station by id or ground point:
  --building ID  a specific passenger train station id
  --at X Z       ground point on the passenger train station

Examples:
  csai allow_intercity_trains off --building 4120
  csai allow_intercity_trains on --at 400 200"""


RELOCATE_BUILDING_GUIDE = """\
Relocate one player-placed service building to a new spot for 20% of its
construction cost, keeping the same building id. Works like the Relocate
button in the building's info window, or check it first with --preview.

Choose the building by id or current ground point:
  --building ID  a specific service building id
  --from X Z     ground point on the building to move

Destination:
  --to X Z       new ground point (snaps to roads or shores the same way
                 csai place_building does)
  --rotation DEGREES
                 new front heading (0 is +z, 90 is +x, 180 is -z, 270 is -x)
                 for rotatable buildings; defaults to the building's current
                 heading if left out

Non-empty landfills and cemeteries must be emptied first, and hydroelectric
dams cannot be relocated.

Examples:
  csai relocate_building --building 39946 --to 720 680 --preview
  csai relocate_building --from 680 680 --to 720 680"""


DISTRICTS_GUIDE = '''\
List every painted district in the city with its id, name, area (ha), centre
coordinates, population, workers/workplaces, industrial specialization and
active policies.

Use csai inspect --district ID_OR_NAME for full district demographics, land
value, pollution, crime and building levels, or csai look --view districts to
see districts drawn on the map.

Examples:
  csai districts
  csai inspect --district "Oak Hills"'''


PAINT_DISTRICT_GUIDE = '''\
Create a new district or extend an existing one on tiles you own.

Choose one shape:
  --at X Z [--radius METRES]
      Paint a circular brush centred at (X, Z). Default radius is 89.2 m
      (minimum 36.7 m, maximum 500 m).
  --from X1 Z1 --to X2 Z2
      Without --radius: paint an axis-aligned rectangle between the two
      corners (at least 40 m wide on both axes).
      With --radius METRES: paint a rounded brush stroke along the segment
      from (X1, Z1) to (X2, Z2) (radius 36.7 m to 500 m).

Options:
  --district ID_OR_NAME  extend an existing district instead of creating one
  --name NAME            custom name for a new district (if omitted, the game
                         assigns a random neighborhood name; cannot combine with
                         --district — use csai rename_district to rename)
  --overwrite            paint over cells belonging to other districts
                         (default preserves existing neighboring districts)
  --preview              report cells, area, skipped/overwritten cells and
                         owned-tile clamping without modifying the map

Examples:
  csai paint_district --from 200 100 --to 420 280 --name "River Farms" --preview
  csai paint_district --from 200 100 --to 420 280 --name "River Farms"
  csai paint_district --at -200 150 --radius 120
  csai paint_district --from -200 150 --to 50 150 --radius 80 --district "Oak Hills"'''


ERASE_DISTRICT_GUIDE = """\
Delete an entire district or erase district cells inside a shape.

Delete a whole district:
  --district ID_OR_NAME [--all]
      Removes every cell belonging to that district and deletes it cleanly.

Erase a shape:
  --at X Z [--radius METRES]
      Erase a circular brush (default radius 89.2 m; minimum 19.2 m, max 500 m).
  --from X1 Z1 --to X2 Z2 [--radius METRES]
      Erase a rectangle (without --radius) or a brush stroke (with --radius).
  --district ID_OR_NAME (optional with geometry)
      Restrict the erase to cells belonging to that district only, leaving
      other districts untouched. Without --district, erases any district in
      the shape.

Pass --preview to see which cells and districts would be removed or shrunk
without modifying the map.

Examples:
  csai erase_district --district "River Farms" --preview
  csai erase_district --district "River Farms"
  csai erase_district --at -200 150 --radius 60
  csai erase_district --district 1 --from 200 100 --to 260 280"""


RENAME_DISTRICT_GUIDE = '''\
Rename an existing district (identified by its id or current name from
csai districts).

Examples:
  csai rename_district 1 "Riverside"
  csai rename_district "Oak Hills" "Old Town"'''


POLICIES_GUIDE = """\
List city-wide or per-district policies (Services, Taxation, City Planning)
and the 4 base-game industrial specializations (Farming, Forestry, Oil, Ore).

Without --district, shows city-wide policy states. Pass --district ID_OR_NAME
to see which policies and industrial specialization are active on one specific
district. Pass --category services|taxation|city_planning|specialization to
filter to one section.

Examples:
  csai policies
  csai policies --district "River Farms"
  csai policies --category taxation
  csai policies --category specialization"""


SET_POLICY_GUIDE = """\
Turn a Services, Taxation or City Planning policy on or off, either city-wide
(default) or for one specific district (--district ID_OR_NAME). Toggling a
policy city-wide also enables or disables it across all existing districts
(matching the game's city-wide policy panel).

NAME matches the policy's display name or slug from csai policies
(case-insensitive). Enabling a taxation policy automatically turns off its
opposing raise/relief pair on the same scope. Industrial specializations are
set per-district with csai set_specialization instead.

Examples:
  csai set_policy "Recycling" on
  csai set_policy heavy_traffic_ban on --district "Old Town"
  csai set_policy "Small Business Enthusiast" off --district 1"""


SET_SPECIALIZATION_GUIDE = '''\
Set or clear a base-game industrial specialization on a painted district:
farming, forestry, oil, ore, or none (generic industry).

Industrial specializations apply per-district only (--district is required).
Use csai look --view natural_resources to locate fertile land, forests, oil
and ore before painting an industrial district. Existing generic or mismatched
industrial buildings inside the district will gradually redevelop into the new
specialization as game time advances.

Examples:
  csai set_specialization farming --district "River Farms"
  csai set_specialization none --district "River Farms"'''


TERRAIN_GUIDE = """\
Inspect ground elevation, slope, water depth, sea level, ownership, natural
resources and the landscaping soil tank. Works even before Landscaping unlocks.

Choose one geometry:
  --at X Z
      Sample one point: ground elevation (plus raw terrain height when a road
      or building flattens it), slope %, water depth, whether it is on an owned
      tile, fertility, and forest coverage %.
  --from X1 Z1 --to X2 Z2
      Sample an elevation profile along a line (every 8 m), reporting start/end
      heights, min/max/mean elevation, net grade %, max local slope %, water
      crossings and an evenly spaced profile table.
  --centre X Z [--width METRES]
      Summarize a square area (default width 200 m, allowed 16 to 1920 m):
      min/max/mean elevation, total relief, max slope %, water %, owned %,
      fertile % and forest %.

Pair with csai look --view terrain_heights to see elevation contour lines.

Examples:
  csai terrain --at 240 -120
  csai terrain --from 100 -100 --to 400 -100
  csai terrain --centre 200 0 --width 300"""


TERRAFORM_GUIDE = """\
Reshape terrain on tiles you own, or buy/dispose soil from the landscaping soil
tank. Always check with --preview first to see exact cost, soil tank delta,
height change, flood risk and any overlapping buildings or roads.

Modes:
  level         flatten terrain toward --height Y (defaults to ground height at
                --at or --from)
  raise         raise terrain by --delta METRES (0.25 to 100; required)
  lower         lower terrain by --delta METRES (0.25 to 100; required)
  soften        smooth rough terrain over --passes N passes (1 to 5; default 2)
  slope         grade a smooth ramp from --from (--start-height Y1) to --to
                (--end-height Y2); omitted endpoint heights sample the ground
  buy_soil      fill the soil tank up to ~95% capacity (no geometry flags)
  dispose_soil  empty the soil tank down to ~5% capacity (no geometry flags)

Shapes (required for level, raise, lower, soften, slope):
  --at X Z [--radius METRES]
      Circular brush (default radius 50 m, allowed 16 to 250 m; not for slope).
  --from X1 Z1 --to X2 Z2
      Without --radius: axis-aligned rectangle (16 to 500 m per side).
      With --radius METRES: rounded brush stroke along the segment (16 to 250 m).

Grid and falloff:
  Terraforming edits the game's 16 m terrain vertex grid with smooth falloff at
  brush edges (raise/lower peak at --delta at the exact brush centre and taper
  to 0 at the rim; level/slope hold a flat inner core and taper to the rim).
  Reported heights are raw grid vertices; csai terrain shows the smooth
  interpolated ground surface.

Safety:
  By default, terraforming refuses if buildings or surface/elevated roads sit
  within the brush footprint (+8 m margin). Pass --force to override.
  Lowering terrain below sea/water level triggers a flood-risk warning; water
  flows in when game time advances.

Pair with csai look --view terrain_heights to inspect updated contours.

Examples:
  csai terraform level --at 300 200 --radius 60 --preview
  csai terraform raise --from 200 100 --to 320 180 --delta 4 --preview
  csai terraform slope --from 200 100 --to 360 100 --radius 40 --preview
  csai terraform soften --at 300 200 --radius 60 --passes 3
  csai terraform buy_soil --preview"""


TREE_TYPES_GUIDE = """\
List base-game trees available for planting, their per-tree cost (typically ₡10),
the default species used when --type is omitted, and the city's current tree
count against the map limit.

Examples:
  csai tree_types"""


PLANT_TREES_GUIDE = """\
Plant one tree or a deterministic grove of trees on owned, dry, unblocked land
to add forestry resources, reduce noise pollution, or beautify an area.

Choose one shape:
  --at X Z
      Without --radius: plant a single tree at (X, Z).
      With --radius METRES: plant a circular grove (radius 8 to 300 m).
  --from X1 Z1 --to X2 Z2
      Without --radius: plant a rectangular grove (4 to 500 m per side).
      With --radius METRES: plant a brush stroke along the segment (8 to 300 m).

Options:
  --type NAME       base-game tree name from csai tree_types (optional; defaults
                    to a standard base-game tree)
  --spacing METRES  distance between trees in a grove (6 to 50 m; default 14 m;
                    only for grove shapes)
  --preview         check count, cost, skipped spots and fertile land overlap
                    without planting

Warning: planting trees permanently clears fertile farmland on any fertile cells
they overlap! Check with csai terrain or --preview before planting near farms.

Pair with csai look --view natural_resources to verify forest coverage.

Examples:
  csai plant_trees --at 300 200 --preview
  csai plant_trees --type "Pine" --at 300 200 --radius 45 --spacing 14 --preview
  csai plant_trees --from 200 100 --to 320 180 --spacing 12"""


REMOVE_TREES_GUIDE = """\
Remove trees on tiles you own inside a circle, rectangle or brush stroke.
Trees that are outside owned tiles or currently burning are skipped.

Choose one shape:
  --at X Z [--radius METRES]
      Circular brush (default radius 40 m, allowed 4 to 300 m).
  --from X1 Z1 --to X2 Z2
      Without --radius: axis-aligned rectangle (4 to 500 m per side).
      With --radius METRES: brush stroke along the segment (4 to 300 m).

Options:
  --type NAME  only remove trees matching this species name from csai tree_types
  --preview    report how many trees would be removed without changing the map

Examples:
  csai remove_trees --at 300 200 --radius 45 --preview
  csai remove_trees --from 200 100 --to 320 180 --type "Pine" """.rstrip()


HISTORY_GUIDE = """\
Read the game's 22 built-in City Statistics historical graphs to spot trends
over time (population growth, birth/death waves, employment, education, taxes
vs expenses, treasury, and imported vs exported goods).

Without metric arguments, prints a compact overview table of all 22 base-game
metrics showing start, min, max, latest, and net change across recorded history.

Pass one or more metric slugs (or names) to print a dated side-by-side
time-series table:
  Economy:      treasury, budget, value, taxation
  Demographics: population, moving, birth, death
  Jobs & Ed:    employment, jobs, education, students
  Tourism:      tourist, tourist_income, happiness
  Zoning:       residential, commercial, industry, office
  Trade/Safety: imported_goods, exported_goods, prisoners

Options:
  --points N    number of evenly spaced dates to show (1 to 256; default 16)

Examples:
  csai history
  csai history population birth death
  csai history taxation budget treasury --points 24
  csai history imported_goods exported_goods"""
