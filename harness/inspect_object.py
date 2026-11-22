FIELD_SEPARATOR = "\t"
AGE_LABELS = (
    ("child", "children"),
    ("teen", "teens"),
    ("young adult", "young adults"),
    ("adult", "adults"),
    ("senior", "seniors"),
)
EDUCATION_LABELS = ("Uneducated", "Educated", "Well educated", "Highly educated")


def format_inspect(answer: dict) -> str:
    kind = answer.get("kind")
    if kind == "service_building":
        return format_service_building(answer)
    if kind == "zoned_building":
        return format_zoned_building(answer)
    if kind == "segment":
        return format_segment(answer)
    if kind == "junction":
        return format_junction(answer)
    if kind == "transit_line":
        return format_transit_line(answer)
    if kind == "district":
        return format_district(answer)
    raise ValueError(f"unsupported inspect kind '{kind}'")


def format_service_building(answer: dict) -> str:
    lines = [f"{answer['name']} (building {answer['id']})"]
    service = answer["service"]
    building_type = answer["building_type"]
    lines.append(f"Type: {building_type} ({service})" if service else f"Type: {building_type}")
    position = f"({answer['x']:.1f}, {answer['z']:.1f})"
    if answer["street"]:
        lines.append(f"Position: {position} on {answer['street']}")
    else:
        lines.append(f"Position: {position}")
    if answer.get("district_id"):
        lines.append(f"District: {answer['district_name']} (district {answer['district_id']})")
    if answer["description"]:
        lines.append(f"Description: {answer['description']}")
    if answer["status"]:
        lines.append(f"Status: {answer['status']}")
    if answer["upkeep"]:
        upkeep = answer["upkeep"]
        lines.append(upkeep if upkeep.lower().startswith("upkeep:") else f"Upkeep: {upkeep}")

    if answer["is_player_building"]:
        if answer["collapsed"]:
            lines.append("Condition: collapsed")
        elif answer["on_fire"]:
            lines.append("Condition: on fire")
        else:
            lines.append(f"Turned on: {'yes' if answer['enabled'] else 'no'}")
            if answer["can_be_emptied"]:
                lines.append(format_emptying(answer))
            if answer.get("supports_intercity_trains"):
                lines.append(f"Allow intercity trains: {'yes' if answer['allow_intercity_trains'] else 'no'}")
            lines.append(format_relocation(answer))

    if answer["stats"]:
        lines += ["", "Stats:", *(f"  {stat}" for stat in answer["stats"])]

    lines += ["", *format_problem_lines(answer["problems"])]
    return "\n".join(lines)


def format_emptying(answer: dict) -> str:
    if answer["emptying"]:
        return "Emptying: yes"
    if answer["can_toggle_emptying"]:
        return "Emptying: no (can be emptied)"
    return "Emptying: no (needs another active receiving facility to start)"


def format_relocation(answer: dict) -> str:
    if answer["can_be_relocated"]:
        cost = round(answer["relocate_cost_cents"] / 100)
        return f"Relocate: yes (₡{cost:,})"
    if answer["relocate_reason"]:
        return f"Relocate: no ({answer['relocate_reason']})"
    return "Relocate: no"


def format_problem_lines(rows: list[str]) -> list[str]:
    if not rows:
        return ["Problems: none"]
    formatted = []
    for row in rows:
        severity, text = row.split(FIELD_SEPARATOR, 1)
        formatted.append(f"  {' '.join(text.split())} ({severity})")
    return ["Problems:", *formatted]


def format_zoned_building(answer: dict) -> str:
    lines = [f"{answer['name']} (building {answer['id']})"]
    zone_type = answer["zone_type"]
    if answer["specialization"]:
        lines.append(f"Type: {zone_type} ({answer['specialization']})")
    else:
        lines.append(f"Type: {zone_type}")
    position = f"({answer['x']:.1f}, {answer['z']:.1f})"
    if answer["street"]:
        lines.append(f"Position: {position} on {answer['street']}")
    else:
        lines.append(f"Position: {position}")
    if answer.get("district_id"):
        lines.append(f"District: {answer['district_name']} (district {answer['district_id']})")
    if answer["status"]:
        lines.append(f"Status: {answer['status']}")

    inactive = answer["abandoned"] or answer["collapsed"]
    lines.append(format_level(answer, inactive))
    if not inactive and answer["level_up_hint"]:
        lines.append(f"Level-up: {' '.join(answer['level_up_hint'].split())}")
    if answer["happiness"]:
        lines.append(f"Happiness: {answer['happiness']}")
    if answer["historical"]:
        lines.append("Historical: yes")

    if not inactive:
        if answer["is_residential"]:
            lines += ["", *format_residents(answer)]
        else:
            lines += ["", *format_workers(answer)]

    lines += ["", *format_problem_lines(answer["problems"])]
    return "\n".join(lines)


def format_level(answer: dict, inactive: bool) -> str:
    level = answer["level"]
    max_level = answer["max_level"]
    base = f"Level: {level} / {max_level}"
    if inactive or not answer["completed"] or level >= max_level:
        return base
    if answer["upgrading"]:
        return f"{base} (upgrading)"
    return f"{base} ({answer['level_progress_pct']}% to next level)"


def format_residents(answer: dict) -> list[str]:
    ages = ", ".join(
        f"{count} {singular if count == 1 else plural}"
        for count, (singular, plural) in zip(answer["age_counts"], AGE_LABELS)
    )
    education = ", ".join(f"{count} {label.lower()}" for count, label in zip(answer["education_counts"], EDUCATION_LABELS))
    return [
        f"Residents: {answer['residents']}",
        f"  Age: {ages}",
        f"  Education: {education}",
    ]


def format_workers(answer: dict) -> list[str]:
    places = answer["workplace_counts"]
    workers = answer["worker_counts"]
    total_places = sum(places)
    total_workers = sum(workers)
    vacant = max(0, total_places - total_workers)
    lines = [f"Workers: {total_workers} / {total_places} ({vacant} vacant)"]
    for label, filled, capacity in zip(EDUCATION_LABELS, workers, places):
        lines.append(f"  {label}: {filled} / {capacity}")
    if answer["overeducated_workers"] > 0:
        lines.append(f"  Overeducated workers: {answer['overeducated_workers']}")
    return lines


def format_elevation(metres: int) -> str:
    if metres > 0:
        return f"+{metres} m"
    if metres < 0:
        return f"{metres} m"
    return "0 m"


def format_segment(answer: dict) -> str:
    lines = [f"{answer['name']} (segment {answer['id']})"]
    lines.append(f"Type: {answer['network_type']}")
    position = f"({answer['x']:.1f}, {answer['z']:.1f})"
    lines.append(f"Position: {position} (outside owned area)" if answer["out_of_area"] else f"Position: {position}")
    if answer.get("district_id"):
        lines.append(f"District: {answer['district_name']} (district {answer['district_id']})")
    start_elev = answer.get("start_elevation", 0)
    end_elev = answer.get("end_elevation", 0)
    has_height = start_elev != 0 or end_elev != 0
    if not has_height:
        lines.append(f"Level: {answer['level']}")
    elif start_elev == end_elev:
        lines.append(f"Level: {answer['level']} ({format_elevation(start_elev)})")
    else:
        lines.append(f"Level: {answer['level']} ({format_elevation(start_elev)} to {format_elevation(end_elev)})")
    if answer["lanes"] > 0:
        if answer["one_way"]:
            direction = f"one-way, {answer['from_junction']} → {answer['to_junction']}"
        else:
            direction = "two-way"
        lines.append(f"Lanes: {answer['lanes']} ({direction})")
    lines.append(f"Length: {answer['length_m']:.0f} m")
    if answer["traffic_flow_pct"] >= 0:
        lines.append(f"Traffic flow: {answer['traffic_flow_pct']}%")
    if answer["has_priority_road"]:
        state = "yes" if answer["priority_road"] else "no"
        note = "" if answer["can_toggle_priority"] else " (cannot be toggled)"
        lines.append(f"Priority road: {state}{note}")
    if answer.get("zoning"):
        lines.append(f"Zoning: {answer['zoning']}")

    lines += ["", "Junctions:"]
    for row in answer["junctions"]:
        junction_id, x, z, count, control, *rest = row.split(FIELD_SEPARATOR)
        elev = int(rest[0]) if rest else 0
        noun = "segment" if count == "1" else "segments"
        details = f"{count} {noun}, {control}" if control else f"{count} {noun}"
        height = f", {format_elevation(elev)}" if (has_height or elev != 0) else ""
        lines.append(f"  {junction_id} at ({x}, {z}){height} ({details})")

    lines += ["", *format_problem_lines(answer["problems"])]
    return "\n".join(lines)


def format_junction(answer: dict) -> str:
    lines = [f"Junction {answer['id']}"]
    position = f"({answer['x']:.1f}, {answer['z']:.1f}), {format_elevation(answer['elevation'])}"
    lines.append(f"Position: {position} (outside owned area)" if answer["out_of_area"] else f"Position: {position}")
    count = answer["segment_count"]
    if answer["is_junction"]:
        lines.append(f"Type: {answer['network_type']} ({count}-way junction)")
    else:
        noun = "segment" if count == 1 else "segments"
        lines.append(f"Type: {answer['network_type']} (not a junction, {count} {noun})")

    if answer["is_junction"]:
        lights_state = "on" if answer["traffic_lights"] else "off"
        if answer["can_toggle_lights"]:
            lines.append(f"Traffic lights: {lights_state} (can be toggled)")
        elif answer["lights_reason"]:
            lines.append(f"Traffic lights: {lights_state} ({answer['lights_reason']})")
        else:
            lines.append(f"Traffic lights: {lights_state}")

        if answer["can_toggle_stop_signs"]:
            lines.append("Stop signs: allowed")
        elif answer["traffic_lights"] and answer["stop_signs_when_lights_off"]:
            lines.append("Stop signs: inactive while traffic lights are on (turn lights off first to edit)")
        elif answer["stop_signs_reason"]:
            lines.append(f"Stop signs: not available ({answer['stop_signs_reason']})")
        else:
            lines.append("Stop signs: not available")

    if answer["legs"]:
        lines += ["", "Legs:"]
        lights_on = answer["traffic_lights"]
        for row in answer["legs"]:
            seg_id, street, seg_type, flow, has_stop, eligible, *rest = row.split(FIELD_SEPARATOR)
            bearing = f", toward {rest[0]}" if rest and rest[0] else ""
            flow_label = {
                "two-way": "two-way, incoming + outgoing",
                "incoming": "one-way incoming",
                "outgoing": "one-way outgoing only",
                "none": "no vehicle lanes",
            }.get(flow, flow)
            if has_stop == "1":
                stop_label = "stop sign (ignored while traffic lights are on)" if lights_on else "stop sign"
            elif eligible == "1":
                stop_label = "no stop sign"
            elif flow == "outgoing":
                stop_label = "outgoing only (no stop sign)"
            else:
                stop_label = "no stop sign"
            lines.append(f"  segment {seg_id}: {street} ({seg_type}{bearing}, {flow_label}) — {stop_label}")

    lines += ["", *format_problem_lines(answer["problems"])]
    return "\n".join(lines)


def format_transit_line(answer: dict) -> str:
    lines = [f"{answer['name']} (line {answer['id']})"]
    lines.append(f"Type: {answer['mode_title']} ({answer['mode']})")
    lines.append(f"Status: {answer['status']}")
    lines.append(f"Schedule: {answer['schedule']}")
    lines.append(f"Color: {answer['color']}")
    length_m = answer["length_m"]
    length_str = f"{length_m / 1000:.2f} km ({length_m:.0f} m)" if length_m >= 1000 else f"{length_m:.0f} m"
    lines.append(f"Length: {length_str}")
    active = answer["active_vehicles"]
    target = answer["target_vehicles"]
    budget = answer["budget_pct"]
    lines.append(f"Vehicles: {active} / {target} (line budget {budget}%)")
    if answer["vehicle_capacity"] > 0:
        lines.append(f"Passengers aboard: {answer['passengers_aboard']} / {answer['vehicle_capacity']}")
    residents = answer["weekly_residents"]
    tourists = answer["weekly_tourists"]
    total = residents + tourists
    lines.append(
        f"Weekly passengers: {total} ({residents} residents, {tourists} tourists; {answer['trips_saved_pct']}% car trips saved)"
    )
    if answer.get("bus_depot_warning"):
        lines.append(f"Warning: {answer['bus_depot_warning']}")

    stops = answer["stops"]
    if stops:
        lines += ["", f"Stops ({len(stops)}):"]
        for row in stops:
            idx, node_id, x, z, elev, location, waiting, hop_m, hop_status = row.split(FIELD_SEPARATOR)
            next_idx = (int(idx) + 1) % len(stops)
            elev_i = int(elev)
            height = f", {format_elevation(elev_i)}" if elev_i != 0 else ""
            loc = f" {location}" if location else ""
            wait_str = f"{waiting} waiting"
            if hop_status == "ok":
                hop_str = f"→ {hop_m} m to stop {next_idx}"
            elif hop_status == "calculating":
                hop_str = f"→ calculating path to stop {next_idx}"
            else:
                hop_str = f"→ NO PATH to stop {next_idx}"
            lines.append(f"  {idx}: ({x}, {z}){height}{loc} — {wait_str} {hop_str}")

    lines += ["", *format_problem_lines(answer["problems"])]
    return "\n".join(lines)


def format_district(answer: dict) -> str:
    lines = [f"{answer['name']} (district {answer['id']})"]
    lines.append(
        f"Area: {answer['area_ha']:.2f} ha ({answer['area_m2']:,.0f} m²) at centre ({answer['centre_x']:.1f}, {answer['centre_z']:.1f})"
    )
    lines.append(
        f"Bounds: x {answer['min_x']:.0f} to {answer['max_x']:.0f}, z {answer['min_z']:.0f} to {answer['max_z']:.0f}"
    )
    spec = answer.get("specialization") or "none (Generic Industry)"
    lines.append(f"Industrial specialization: {spec}")

    policies = answer.get("policies") or []
    if policies:
        by_cat: dict[str, list[str]] = {}
        for row in policies:
            category, pname = row.split(FIELD_SEPARATOR, 1)
            by_cat.setdefault(category, []).append(pname)
        lines += ["", f"Policies ({len(policies)}):"]
        for category, names in by_cat.items():
            lines.append(f"  {category}: {', '.join(names)}")
    else:
        lines += ["", "Policies: none"]

    if answer.get("stats_pending"):
        lines += [
            "",
            "Stats: pending (newly painted district — stats will populate after advancing game time).",
        ]
        return "\n".join(lines)

    delta = answer["population_delta"]
    delta_str = f"+{delta:,}" if delta > 0 else f"{delta:,}"
    ages = ", ".join(
        f"{count:,} {singular if count == 1 else plural}"
        for count, (singular, plural) in zip(answer["age_counts"], AGE_LABELS)
    )
    edu_rates = answer["education_rates"]
    edu_str = (
        f"Elementary {edu_rates[0]}%, High School {edu_rates[1]}%, University {edu_rates[2]}%"
        if len(edu_rates) >= 3
        else ""
    )
    lines += [
        "",
        "Stats:",
        f"  Population: {answer['population']:,} ({delta_str}/week)",
        f"  Households: {answer['households']:,} / {answer['household_capacity']:,}",
        f"  Happiness: {answer['happiness']}%",
        f"  Age: {ages}",
        f"  Jobs: {answer['workers']:,} / {answer['workplaces']:,} workers (unemployment {answer['unemployment_pct']}%)",
    ]
    if edu_str:
        lines.append(f"  Education: {edu_str}")
    lines.append(f"  Tourists: {answer['tourists_weekly']:,}/week")
    lines.append(f"  Land value: ₡{answer['land_value']:,}/m²")
    lines.append(f"  Ground pollution: {answer['ground_pollution_pct']}%")
    lines.append(f"  Crime rate: {answer['crime_rate_pct']}%")

    level_items = [
        ("Residential", answer.get("avg_level_res", 0.0)),
        ("Commercial", answer.get("avg_level_com", 0.0)),
        ("Industrial", answer.get("avg_level_ind", 0.0)),
        ("Office", answer.get("avg_level_off", 0.0)),
    ]
    active_levels = [f"{label} {lvl:.1f}" for label, lvl in level_items if lvl > 0]
    if active_levels:
        lines.append(f"  Average building levels: {', '.join(active_levels)}")

    return "\n".join(lines)
