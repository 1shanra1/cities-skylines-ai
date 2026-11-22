FIELD_SEPARATOR = "\t"

DEFAULT_TERRAIN_AREA_WIDTH = 200.0
MIN_TERRAIN_AREA_WIDTH = 16.0
MAX_TERRAIN_AREA_WIDTH = 1920.0

DEFAULT_TERRAFORM_RADIUS = 50.0
MIN_TERRAFORM_RADIUS = 16.0
MAX_TERRAFORM_RADIUS = 250.0
MIN_TERRAFORM_RECT_SIDE = 16.0
MAX_TERRAFORM_RECT_SIDE = 500.0
MIN_TERRAFORM_DELTA = 0.25
MAX_TERRAFORM_DELTA = 100.0
DEFAULT_SOFTEN_PASSES = 2
MIN_SOFTEN_PASSES = 1
MAX_SOFTEN_PASSES = 5

DEFAULT_TREE_SPACING = 14.0
MIN_TREE_SPACING = 6.0
MAX_TREE_SPACING = 50.0
MIN_PLANT_TREE_RADIUS = 8.0
MAX_TREE_RADIUS = 300.0
DEFAULT_REMOVE_TREE_RADIUS = 40.0
MIN_REMOVE_TREE_RADIUS = 4.0
MIN_TREE_RECT_SIDE = 4.0
MAX_TREE_RECT_SIDE = 500.0

TERRAFORM_MODES = ("level", "raise", "lower", "soften", "slope", "buy_soil", "dispose_soil")
SOIL_MODES = ("buy_soil", "dispose_soil")


def format_money(cents: int) -> str:
    amount = round(cents / 100)
    return f"-₡{abs(amount):,}" if amount < 0 else f"₡{amount:,}"


def format_terrain(answer: dict) -> str:
    mode = answer["mode"]
    sea_level = answer["sea_level"]
    lines: list[str] = []

    if mode == "point":
        x, z = answer["x"], answer["z"]
        raw_y, final_y = answer["raw_y"], answer["final_y"]
        slope_pct = answer["slope_pct"]
        lines.append(f"Terrain at ({x:.1f}, {z:.1f}):")
        if abs(final_y - raw_y) >= 0.05:
            lines.append(f"  Elevation: {final_y:.1f} m (raw {raw_y:.1f} m), slope {slope_pct:.1f}%")
        else:
            lines.append(f"  Elevation: {final_y:.1f} m, slope {slope_pct:.1f}%")
        if answer.get("has_water"):
            lines.append(
                f"  Water: yes (surface {answer['water_level']:.1f} m, depth {answer['water_depth']:.1f} m; "
                f"sea level {sea_level:.1f} m)"
            )
        else:
            lines.append(f"  Water: none (sea level {sea_level:.1f} m)")
        ownership = "owned tile" if answer.get("owned") else "outside owned tiles"
        fertility = "fertile" if answer.get("fertile") else "not fertile"
        lines.append(f"  Land: {ownership}; {fertility}, forest {answer['forest_pct']:.0f}%")

    elif mode == "line":
        x1, z1 = answer["x1"], answer["z1"]
        x2, z2 = answer["x2"], answer["z2"]
        sample_count = answer["sample_count"]
        water_samples = answer["water_samples"]
        out_samples = answer["out_of_area_samples"]
        lines.append(
            f"Terrain profile from ({x1:.1f}, {z1:.1f}) to ({x2:.1f}, {z2:.1f}) "
            f"({answer['length_m']:.1f} m, {sample_count} samples):"
        )
        lines.append(
            f"  Elevation: start {answer['start_y']:.1f} m → end {answer['end_y']:.1f} m "
            f"(min {answer['min_y']:.1f} m, max {answer['max_y']:.1f} m, mean {answer['mean_y']:.1f} m)"
        )
        lines.append(
            f"  Grade: net {answer['net_grade_pct']:+.1f}%, max local slope {answer['max_slope_pct']:.1f}% "
            f"(sea level {sea_level:.1f} m)"
        )
        water_part = f"{water_samples}/{sample_count} samples in water" if water_samples else "dry"
        owned_part = f"{out_samples}/{sample_count} outside owned tiles" if out_samples else "all on owned tiles"
        lines.append(f"  Coverage: {water_part}; {owned_part}")

        profile = answer.get("profile") or []
        if profile:
            rows = []
            for raw in profile:
                dist_m, px, pz, py, water_depth, slope_pct = raw.split(FIELD_SEPARATOR)
                depth_val = float(water_depth)
                water_str = f"{depth_val:.1f} m" if depth_val > 0.05 else "-"
                rows.append([
                    f"{float(dist_m):.0f} m",
                    f"({float(px):.1f}, {float(pz):.1f})",
                    f"{float(py):.1f} m",
                    water_str,
                    f"{float(slope_pct):.1f}%",
                ])
            lines += ["", "Profile:", *format_table(["dist", "position", "elevation", "water", "slope"], rows)]

    elif mode == "area":
        cx, cz = answer["centre_x"], answer["centre_z"]
        width = answer["width"]
        half = width / 2.0
        lines.append(
            f"Terrain area around ({cx:.1f}, {cz:.1f}) ({width:.0f} m × {width:.0f} m; "
            f"x {cx - half:.0f} to {cx + half:.0f}, z {cz - half:.0f} to {cz + half:.0f}):"
        )
        lines.append(
            f"  Elevation: min {answer['min_y']:.1f} m, max {answer['max_y']:.1f} m, "
            f"mean {answer['mean_y']:.1f} m (relief {answer['relief_m']:.1f} m; sea level {sea_level:.1f} m)"
        )
        lines.append(f"  Max slope: {answer['max_slope_pct']:.1f}%")
        lines.append(f"  Water: {answer['water_pct']:.1f}% | Owned land: {answer['owned_pct']:.1f}%")
        lines.append(f"  Resources: fertile {answer['fertile_pct']:.1f}%, forest {answer['forest_pct']:.1f}%")

    else:
        lines.append(f"Terrain ({mode}): sea level {sea_level:.1f} m.")

    lines += ["", *_soil_tank_footer(answer)]
    return "\n".join(lines)


def _soil_tank_footer(answer: dict) -> list[str]:
    footer: list[str] = []
    if answer.get("unlimited_soil"):
        footer.append("Soil tank: Unlimited Soil active (no soil capacity limit).")
    else:
        buy_cost = answer.get("buy_soil_cost_cents", 0)
        dispose_cost = answer.get("dispose_soil_cost_cents", 0)
        cost_parts = []
        if buy_cost > 0:
            cost_parts.append(f"buy to ~95%: {format_money(buy_cost)}")
        if dispose_cost > 0:
            cost_parts.append(f"dispose to ~5%: {format_money(dispose_cost)}")
        cost_note = f" ({'; '.join(cost_parts)})" if cost_parts else ""
        footer.append(
            f"Soil tank: {answer['dirt_pct']:.1f}% full "
            f"({answer['dirt_buffer']:,} / {answer['dirt_capacity']:,}){cost_note}."
        )
    if not answer.get("landscaping_unlocked", True):
        unlock_text = answer.get("landscaping_unlock_text") or ""
        suffix = f" ({unlock_text})" if unlock_text else ""
        footer.append(f"Landscaping: locked{suffix}.")
    return footer


def format_terraform(answer: dict, preview: bool) -> str:
    mode = answer["mode"]
    applied = bool(answer.get("applied"))
    cost = format_money(answer.get("cost_cents", 0))
    soil_delta = answer.get("soil_delta", 0)
    dirt_before = answer.get("dirt_buffer_before", 0)
    dirt_after = answer.get("dirt_buffer_after", 0)
    pct_before = answer.get("dirt_pct_before", 0.0)
    pct_after = answer.get("dirt_pct_after", 0.0)
    unlimited = bool(answer.get("unlimited_soil"))
    errors = answer.get("errors") or []
    note = answer.get("note") or ""

    if mode in SOIL_MODES:
        verb_ing = "buying soil" if mode == "buy_soil" else "disposing soil"
        verb_past = "Bought soil" if mode == "buy_soil" else "Disposed soil"
        if preview:
            if soil_delta == 0 and not errors:
                headline = f"Preview of {verb_ing}: no soil change needed (cost {cost}). Nothing was changed."
            else:
                headline = (
                    f"Preview of {verb_ing}: would cost {cost} "
                    f"(soil tank {pct_before:.1f}% → {pct_after:.1f}%). Nothing was changed."
                )
        elif applied:
            headline = f"{verb_past} for {cost} (soil tank {pct_before:.1f}% → {pct_after:.1f}%)."
        elif errors:
            headline = f"Did not complete {verb_ing}."
        else:
            headline = f"No soil change applied ({verb_ing})."

        lines = [headline]
        if not unlimited and dirt_before != dirt_after:
            lines.append(
                f"Soil tank: {pct_before:.1f}% → {pct_after:.1f}% "
                f"(delta {soil_delta:+,}; {dirt_before:,} → {dirt_after:,})."
            )
        if note:
            lines.append(note)
        if errors:
            refusal = "The game would refuse it" if preview else "The game refused it"
            lines.append(f"{refusal}: {'; '.join(errors)}")
        return "\n".join(lines)

    vertices = answer.get("vertices_changed", 0)
    v_noun = "vertex" if vertices == 1 else "vertices"
    if preview:
        if vertices == 0 and not errors:
            headline = f"Preview of terraform {mode}: 0 terrain vertices would change (cost {cost}). Nothing was changed."
        else:
            headline = f"Preview of terraform {mode}: would modify {vertices} {v_noun} for {cost}. Nothing was changed."
    elif applied:
        headline = f"Terraformed ({mode}): modified {vertices} {v_noun} for {cost}."
    elif errors:
        headline = f"Did not terraform ({mode})."
    else:
        headline = f"Terraformed ({mode}): 0 terrain vertices changed (cost {cost})."

    lines = [headline]

    max_delta_m = answer.get("max_delta_m", 0.0)
    if vertices > 0 or max_delta_m > 0:
        lines.append(
            f"Elevation: {answer['min_y_before']:.1f}–{answer['max_y_before']:.1f} m → "
            f"{answer['min_y_after']:.1f}–{answer['max_y_after']:.1f} m "
            f"(max change {max_delta_m:.2f} m)."
        )

    if unlimited:
        lines.append("Soil tank: Unlimited Soil active.")
    elif soil_delta != 0 or dirt_before != dirt_after:
        lines.append(
            f"Soil tank: {pct_before:.1f}% → {pct_after:.1f}% "
            f"(delta {soil_delta:+,}; {dirt_before:,} → {dirt_after:,})."
        )
    else:
        lines.append(f"Soil tank: {pct_before:.1f}% (unchanged; {dirt_after:,}).")

    if answer.get("clamped_to_owned"):
        lines.append("Note: part of the requested shape lay outside your owned map tiles and was clamped to owned land.")

    flood_risk = answer.get("flood_risk_vertices", 0)
    if flood_risk > 0:
        fv_noun = "vertex" if flood_risk == 1 else "vertices"
        sea_level = answer.get("sea_level", 0.0)
        tense = "would lie" if preview else "now lie"
        lines.append(
            f"Warning: {flood_risk} modified {fv_noun} {tense} below sea/water level ({sea_level:.1f} m) "
            "— water will flood into lowered ground when game time advances."
        )

    if note:
        lines.append(note)

    collisions = answer.get("collisions") or []
    if collisions:
        heading = (
            "Overlapping structures that would block terraforming (pass --force to override):"
            if preview
            else "Overlapping structures blocking terraforming (pass --force to override):"
        )
        lines.append(heading)
        for row in collisions:
            parts = row.split(FIELD_SEPARATOR)
            if len(parts) >= 3:
                kind, obj_id, desc = parts[0], parts[1], parts[2]
                lines.append(f"  {kind} {obj_id}: {desc}")
            else:
                lines.append(f"  {row}")

    if errors:
        refusal = "The game would refuse it" if preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(errors)}")
    elif not preview and applied:
        lines.append("Use csai look --view terrain_heights to inspect the updated terrain contours.")

    return "\n".join(lines)


def format_tree_types(answer: dict) -> str:
    lines: list[str] = []
    if not answer.get("unlocked", True):
        unlock_text = answer.get("unlock_text") or ""
        suffix = f" ({unlock_text})" if unlock_text else ""
        lines.append(f"Landscaping and tree planting are not unlocked yet{suffix}.")

    tree_count = answer.get("tree_count", 0)
    max_trees = answer.get("max_trees", 262139)
    default_tree = answer.get("default_tree") or ""
    default_note = f" Default species: {default_tree}." if default_tree else ""
    lines.append(f"Active trees on map: {tree_count:,} / {max_trees:,}.{default_note}")

    rows = answer.get("trees") or []
    if rows:
        table_rows = []
        for raw in rows:
            parts = raw.split(FIELD_SEPARATOR)
            name = parts[0]
            cost = format_money(int(parts[1])) if len(parts) >= 2 else "-"
            table_rows.append([name, cost])
        lines += ["", *format_table(["name", "cost"], table_rows)]
    else:
        lines.append("No base-game trees loaded.")

    lines += ["", "Use csai plant_trees [--type NAME] (--at X Z [--radius M] | --from X Z --to X Z [--radius M]) to plant trees."]
    return "\n".join(lines)


def format_plant_trees(answer: dict, preview: bool) -> str:
    tree_type = answer.get("tree_type") or "trees"
    count = answer.get("count", 0)
    planted = bool(answer.get("planted"))
    cost = format_money(answer.get("cost_cents", 0))
    unit_cost = format_money(answer.get("unit_cost_cents", 0))
    t_noun = "tree" if count == 1 else "trees"
    errors = answer.get("errors") or []

    if preview:
        if count == 0:
            headline = f"Preview of planting {tree_type}: 0 trees would be planted (cost {cost}). Nothing was changed."
        else:
            headline = f"Preview of planting {tree_type}: would plant {count} {t_noun} for {cost} ({unit_cost} each). Nothing was changed."
    elif planted:
        headline = f"Planted {count} {tree_type} {t_noun} for {cost} ({unit_cost} each)."
    elif errors:
        headline = f"Did not plant {tree_type}."
    else:
        headline = f"Planted 0 {tree_type} trees (cost {cost})."

    lines = [headline]

    skipped_out = answer.get("skipped_out_of_area", 0)
    skipped_water = answer.get("skipped_water", 0)
    skipped_blocked = answer.get("skipped_blocked", 0)
    total_skipped = skipped_out + skipped_water + skipped_blocked
    if total_skipped > 0:
        parts = []
        if skipped_out:
            parts.append(f"{skipped_out} outside owned tiles")
        if skipped_water:
            parts.append(f"{skipped_water} in water")
        if skipped_blocked:
            parts.append(f"{skipped_blocked} blocked by buildings, roads or existing trees")
        verb = "Would skip" if preview else "Skipped"
        spot_noun = "spot" if total_skipped == 1 else "spots"
        lines.append(f"{verb} {total_skipped} candidate {spot_noun} ({', '.join(parts)}).")

    fertile = answer.get("fertile_cells_affected", 0)
    if fertile > 0:
        c_noun = "cell" if fertile == 1 else "cells"
        verb = "would overlap" if preview else "overlapped"
        lines.append(
            f"Warning: planting here {verb} {fertile} fertile farmland {c_noun} "
            "— planting trees permanently clears fertile farmland on those cells!"
        )

    total = answer.get("tree_count_total", 0)
    max_trees = answer.get("max_trees", 262139)
    label = "Current trees on map" if preview else "Trees on map"
    lines.append(f"{label}: {total:,} / {max_trees:,}.")

    if errors:
        refusal = "The game would refuse it" if preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(errors)}")
    elif not preview and planted:
        lines.append(
            "Use csai look --view natural_resources to verify forest coverage "
            "(noise pollution reduction updates as game time advances)."
        )

    return "\n".join(lines)


def format_remove_trees(answer: dict, preview: bool) -> str:
    count = answer.get("count", 0)
    removed = bool(answer.get("removed"))
    t_noun = "tree" if count == 1 else "trees"
    tree_filter = answer.get("tree_type_filter") or ""
    filter_note = f" matching '{tree_filter}'" if tree_filter else ""
    errors = answer.get("errors") or []

    if preview:
        headline = f"Preview of removing trees{filter_note}: would remove {count} {t_noun}. Nothing was changed."
    elif removed:
        headline = f"Removed {count} {t_noun}{filter_note}."
    elif errors:
        headline = f"Did not remove trees{filter_note}."
    else:
        headline = f"Removed 0 trees{filter_note}."

    lines = [headline]

    skipped_out = answer.get("skipped_out_of_area", 0)
    skipped_burning = answer.get("skipped_burning", 0)
    if skipped_out or skipped_burning:
        parts = []
        if skipped_out:
            parts.append(f"{skipped_out} outside owned tiles")
        if skipped_burning:
            parts.append(f"{skipped_burning} currently burning")
        verb = "Would skip" if preview else "Skipped"
        lines.append(f"{verb}: {', '.join(parts)}.")

    total = answer.get("tree_count_total", 0)
    label = "Current trees on map" if preview else "Trees remaining on map"
    lines.append(f"{label}: {total:,}.")

    if errors:
        refusal = "The game would refuse it" if preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(errors)}")

    return "\n".join(lines)


def format_table(headings: list[str], rows: list[list[str]]) -> list[str]:
    widths = [max(len(cell) for cell in column) for column in zip(headings, *rows)]
    return ["  " + "  ".join(cell.ljust(width) for cell, width in zip(row, widths)).rstrip() for row in [headings, *rows]]
