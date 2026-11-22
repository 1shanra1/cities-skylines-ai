FIELD_SEPARATOR = "\t"
DEFAULT_BRUSH_RADIUS = 89.2
MIN_PAINT_RADIUS = 36.7
MIN_ERASE_RADIUS = 19.2
MAX_BRUSH_RADIUS = 500.0
MIN_RECT_SIDE = 40.0


def format_districts(answer: dict) -> str:
    if not answer.get("unlocked", True):
        unlock_text = answer.get("unlock_text") or ""
        suffix = f" ({unlock_text})" if unlock_text else ""
        return f"Districts are not unlocked yet{suffix}."

    count = answer.get("count", 0)
    max_districts = answer.get("max_districts", 127)
    rows = answer.get("districts") or []
    if count == 0 or not rows:
        return f"No districts painted yet (0 / {max_districts})."

    noun = "district" if count == 1 else "districts"
    table_rows = []
    any_pending = False
    for raw in rows:
        (
            did,
            name,
            area_ha,
            cx,
            cz,
            pop,
            _households,
            workers,
            workplaces,
            spec,
            policy_count,
            policies_csv,
            *rest,
        ) = raw.split(FIELD_SEPARATOR)
        pending = bool(rest and rest[0] == "1")
        if pending:
            any_pending = True
            pop_str = "pending"
            jobs_str = "pending"
        else:
            pop_str = f"{int(pop):,}"
            jobs_str = f"{int(workers):,}/{int(workplaces):,}"
        policies_str = policies_csv if policies_csv else (f"{policy_count} active" if int(policy_count) > 0 else "-")
        table_rows.append([
            did,
            name,
            f"{area_ha} ha",
            f"({cx}, {cz})",
            pop_str,
            jobs_str,
            spec or "-",
            policies_str,
        ])
    lines = [
        f"Found {count} {noun} ({count} / {max_districts}).",
        "",
        *format_table(["id", "name", "area", "centre", "pop", "jobs", "specialization", "policies"], table_rows),
    ]
    if any_pending:
        lines += ["", "Note: stats marked 'pending' belong to newly painted districts and populate after advancing game time."]
    return "\n".join(lines)


def format_paint_district(answer: dict, preview: bool, extending: bool) -> str:
    did = answer.get("district_id", 0)
    name = answer.get("name") or ""
    area_ha = answer.get("area_ha", 0.0)
    cx = answer.get("centre_x", 0.0)
    cz = answer.get("centre_z", 0.0)
    changed = answer.get("cells_changed", 0)
    cell_noun = "cell" if changed == 1 else "cells"

    if did and name:
        label = f"'{name}' (district {did})"
    elif did:
        label = f"district {did}"
    elif name:
        label = f"'{name}'"
    else:
        label = "new district"

    if preview:
        if extending:
            headline = (
                f"Preview of extending {label}: would paint {changed} {cell_noun} "
                f"(total area {area_ha:.2f} ha, centre ({cx:.1f}, {cz:.1f})). Nothing was changed."
            )
        else:
            name_note = f" '{name}'" if name else ""
            headline = (
                f"Preview of new district{name_note}: would paint {changed} {cell_noun} "
                f"(area {area_ha:.2f} ha, centre ({cx:.1f}, {cz:.1f})). Nothing was changed."
            )
    elif answer.get("created"):
        headline = (
            f"Created district '{name}' as district {did} "
            f"({changed} {cell_noun}, {area_ha:.2f} ha, centre ({cx:.1f}, {cz:.1f}))."
        )
    elif changed > 0:
        headline = (
            f"Extended {label} (+{changed} {cell_noun}; now {area_ha:.2f} ha, centre ({cx:.1f}, {cz:.1f}))."
        )
    else:
        headline = f"Did not paint {label} (0 cells changed)."

    lines = [headline]

    skipped = answer.get("cells_skipped_existing", 0)
    if skipped > 0:
        s_noun = "cell" if skipped == 1 else "cells"
        verb = "would be skipped" if preview else "skipped"
        lines.append(
            f"Preserved {skipped} {s_noun} already belonging to other districts ({verb}; pass --overwrite to paint over them)."
        )

    overwritten = answer.get("cells_overwritten", 0)
    if overwritten > 0:
        o_noun = "cell" if overwritten == 1 else "cells"
        verb = "Would overwrite" if preview else "Overwrote"
        lines.append(f"{verb} {overwritten} {o_noun} from neighboring districts.")

    if answer.get("clamped_to_owned"):
        lines.append("Note: part of the requested shape lay outside your owned map tiles and was clamped to owned land.")

    affected = answer.get("affected_districts") or []
    if affected:
        lines.append("Neighboring districts that would be affected:" if preview else "Neighboring districts affected:")
        for row in affected:
            aid, aname, status = row.split(FIELD_SEPARATOR)
            lines.append(f"  {aname} (district {aid}): {status}")

    errors = answer.get("errors") or []
    if errors:
        refusal = "The game would refuse it" if preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(errors)}")
    elif not preview and (answer.get("created") or changed > 0):
        lines.append("Use csai look --view districts to view districts on the map.")

    return "\n".join(lines)


def format_erase_district(answer: dict, preview: bool) -> str:
    cells = answer.get("cells_erased", 0)
    cell_noun = "cell" if cells == 1 else "cells"
    removed = answer.get("removed_districts") or []
    shrunk = answer.get("shrunk_districts") or []
    errors = answer.get("errors") or []

    if preview:
        if cells == 0 and not removed and not shrunk:
            headline = "Preview of erasing districts: 0 cells would be erased. Nothing was changed."
        else:
            headline = f"Preview of erasing districts: would erase {cells} {cell_noun}. Nothing was changed."
    elif answer.get("erased") or cells > 0 or removed:
        headline = f"Erased {cells} district {cell_noun}."
    else:
        headline = "No district cells were erased."

    lines = [headline]

    if removed:
        lines.append("Districts that would be removed completely:" if preview else "Removed districts:")
        for row in removed:
            did, dname = row.split(FIELD_SEPARATOR)
            lines.append(f"  {dname} (district {did})")

    if shrunk:
        lines.append("Districts that would shrink:" if preview else "Shrunk districts:")
        for row in shrunk:
            did, dname, area_ha = row.split(FIELD_SEPARATOR)
            lines.append(f"  {dname} (district {did}): {area_ha} ha remaining")

    if errors:
        refusal = "The game would refuse it" if preview else "The game refused it"
        lines.append(f"{refusal}: {'; '.join(errors)}")

    return "\n".join(lines)


def format_rename_district(answer: dict) -> str:
    if answer["old_name"] == answer["name"]:
        return f"District {answer['id']} is already named '{answer['name']}'."
    return f"Renamed district {answer['id']} from '{answer['old_name']}' to '{answer['name']}'."


def format_policies(answer: dict, category_filter: str = "") -> str:
    is_district = answer.get("scope") == "district"
    if is_district:
        header = f"Policies for '{answer['district_name']}' (district {answer['district_id']})"
    else:
        header = "City-wide Policies"

    sections: list[list[str]] = [[header]]

    policies_rows = answer.get("policies") or []
    show_policies = category_filter != "specialization"
    if show_policies:
        if not answer.get("policies_unlocked", True) and not policies_rows:
            unlock = answer.get("policies_unlock_text") or ""
            suffix = f" ({unlock})" if unlock else ""
            sections.append([f"Policies are not unlocked yet{suffix}."])
        else:
            if not answer.get("policies_unlocked", True):
                unlock = answer.get("policies_unlock_text") or ""
                suffix = f" ({unlock})" if unlock else ""
                sections.append([f"Policies feature locked{suffix}."])
            grouped: dict[str, list[list[str]]] = {}
            for raw in policies_rows:
                category, slug, name, active, unlocked, unlock_text, description = raw.split(FIELD_SEPARATOR)
                if unlocked != "1":
                    status = f"locked ({unlock_text})" if unlock_text else "locked"
                elif active == "1":
                    status = "[ON]"
                else:
                    status = "[off]"
                grouped.setdefault(category, []).append([status, name, slug, description])
            for category, rows in grouped.items():
                sections.append([category, *format_table(["status", "name", "slug", "description"], rows)])

    spec_rows = answer.get("specializations") or []
    show_specs = category_filter in ("", "specialization")
    if show_specs:
        if is_district:
            active_spec = answer.get("active_specialization") or "none (Generic Industry)"
            spec_title = f"Industrial Specializations (active: {active_spec})"
        else:
            spec_title = "Industrial Specializations (apply per-district with csai set_specialization)"

        if not answer.get("specializations_unlocked", True) and not spec_rows:
            unlock = answer.get("specializations_unlock_text") or ""
            suffix = f" ({unlock})" if unlock else ""
            sections.append([spec_title, f"  Not unlocked yet{suffix}."])
        elif spec_rows:
            table_rows = []
            for raw in spec_rows:
                slug, name, active, unlocked, unlock_text, description = raw.split(FIELD_SEPARATOR)
                if unlocked != "1":
                    status = f"locked ({unlock_text})" if unlock_text else "locked"
                elif is_district:
                    status = "[ON]" if active == "1" else "[off]"
                else:
                    status = "per-district"
                table_rows.append([status, name, slug, description])
            sections.append([spec_title, *format_table(["status", "name", "slug", "description"], table_rows)])

    if category_filter == "specialization":
        sections.append(["Use csai set_specialization {farming|forestry|oil|ore|none} --district REF to set a district's industrial specialization."])
    elif is_district and category_filter == "":
        sections.append([
            "Use csai set_policy NAME on|off [--district REF] to toggle a policy (NAME can be the policy name or slug), "
            "or csai set_specialization {farming|forestry|oil|ore|none} --district REF for industrial specialization."
        ])
    else:
        sections.append(["Use csai set_policy NAME on|off [--district REF] to toggle a policy (NAME can be the policy name or slug)."])

    return "\n\n".join("\n".join(section) for section in sections if section)


def format_set_policy(answer: dict) -> str:
    is_district = answer.get("scope") == "district"
    policy = answer["policy"]
    category = answer.get("category") or ""
    cat_note = f" ({category})" if category else ""
    state_word = "on" if answer["active"] else "off"

    if is_district:
        target = f"district '{answer['district_name']}' (district {answer['district_id']})"
    else:
        target = "city-wide"

    if answer["was_active"] == answer["active"]:
        lines = [f"Policy '{policy}' is already {state_word} {'on ' + target if is_district else target}."]
    else:
        verb = "Enabled" if answer["active"] else "Disabled"
        if is_district:
            lines = [f"{verb} '{policy}'{cat_note} on {target}."]
        else:
            affected = answer.get("districts_affected", 0)
            if affected > 0:
                d_noun = "district" if affected == 1 else "districts"
                lines = [f"{verb} '{policy}'{cat_note} city-wide (applies across the city, including {affected} {d_noun})."]
            else:
                lines = [f"{verb} '{policy}'{cat_note} city-wide."]

    cleared = answer.get("cleared_opposite") or ""
    if cleared:
        lines.append(f"Automatically turned off opposing taxation policy '{cleared}'.")

    return "\n".join(lines)


def format_set_specialization(answer: dict) -> str:
    label = f"'{answer['district_name']}' (district {answer['district_id']})"
    previous = answer.get("previous") or "Generic"
    current = answer.get("specialization") or ""

    if not answer.get("changed", True):
        if current:
            return f"District {label} already has the {current} industrial specialization."
        return f"District {label} already has no industrial specialization (Generic Industry)."

    if current:
        lines = [
            f"Set industrial specialization for {label}: {previous} → {current}.",
            "Note: existing generic or mismatched industrial buildings in this district will gradually redevelop into the new specialization as game time advances.",
        ]
    else:
        lines = [
            f"Cleared industrial specialization for {label}: {previous} → Generic Industry.",
            "Note: existing specialized industrial buildings in this district will gradually redevelop into generic industry as game time advances.",
        ]
    return "\n".join(lines)


def format_table(headings: list[str], rows: list[list[str]]) -> list[str]:
    widths = [max(len(cell) for cell in column) for column in zip(headings, *rows)]
    return ["  " + "  ".join(cell.ljust(width) for cell, width in zip(row, widths)).rstrip() for row in [headings, *rows]]
