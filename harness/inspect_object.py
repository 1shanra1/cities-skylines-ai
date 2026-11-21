FIELD_SEPARATOR = "\t"


def format_inspect(answer: dict) -> str:
    kind = answer.get("kind")
    if kind == "service_building":
        return format_service_building(answer)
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
