FIELD_SEPARATOR = "\t"
DEFAULT_HISTORY_POINTS = 16
MAX_HISTORY_POINTS = 256


def format_value(raw: str, unit: str) -> str:
    if raw == "":
        return "-"
    val = float(raw)
    if unit == "money":
        rounded = round(val)
        return f"-₡{abs(rounded):,}" if rounded < 0 else f"₡{rounded:,}"
    if unit == "pct":
        return f"{val:.1f}%"
    if unit == "edu":
        return f"{val:.2f}"
    return f"{round(val):,}"


def format_delta(start_raw: str, end_raw: str, unit: str) -> str:
    if start_raw == "" or end_raw == "":
        return "-"
    diff = float(end_raw) - float(start_raw)
    if abs(diff) < 1e-6:
        return "0"
    sign = "+" if diff > 0 else "-"
    mag = abs(diff)
    if unit == "money":
        return f"{sign}₡{round(mag):,}"
    if unit == "pct":
        return f"{sign}{mag:.1f}pp"
    if unit == "edu":
        return f"{sign}{mag:.2f}"
    return f"{sign}{round(mag):,}"


def format_history(answer: dict) -> str:
    mode = answer.get("mode", "overview")
    sample_count = answer.get("sample_count", 0)
    start_date = answer.get("start_date") or ""
    end_date = answer.get("end_date") or ""
    metrics_rows = answer.get("metrics") or []

    parsed_metrics = [row.split(FIELD_SEPARATOR) for row in metrics_rows]

    if sample_count == 0:
        lines = ["No historical statistics recorded yet (advance game time by at least one week for samples to accumulate)."]
        if mode == "overview" and parsed_metrics:
            slugs = ", ".join(m[0] for m in parsed_metrics)
            lines += ["", f"Available metrics: {slugs}"]
        return "\n".join(lines)

    span = f"{start_date} → {end_date}" if start_date and end_date else "recorded history"

    if mode == "overview":
        lines = [f"City Statistics History ({span}; {sample_count} samples)"]
        grouped: dict[str, list[list[str]]] = {}
        for slug, name, category, unit, _cnt, first, lo, hi, last in parsed_metrics:
            grouped.setdefault(category, []).append([
                slug,
                name,
                format_value(first, unit),
                format_value(lo, unit),
                format_value(hi, unit),
                format_value(last, unit),
                format_delta(first, last, unit),
            ])
        for category, rows in grouped.items():
            lines += ["", category, *format_table(["metric", "name", "start", "min", "max", "latest", "change"], rows)]
        lines += ["", "Use csai history METRIC [METRIC ...] [--points N] for dated time-series tables (for example: csai history population birth death)."]
        return "\n".join(lines)

    points_returned = answer.get("points_returned", 0)
    titles = ", ".join(m[1] for m in parsed_metrics)
    lines = [f"History for {titles} ({span}; showing {points_returned} of {sample_count} samples)"]

    summary_rows = []
    for slug, name, _cat, unit, _cnt, first, lo, hi, last in parsed_metrics:
        summary_rows.append([
            slug,
            name,
            format_value(first, unit),
            format_value(lo, unit),
            format_value(hi, unit),
            format_value(last, unit),
            format_delta(first, last, unit),
        ])
    lines += ["", *format_table(["metric", "name", "start", "min", "max", "latest", "change"], summary_rows)]

    data_rows = answer.get("rows") or []
    if data_rows:
        headings = ["date", *(m[0] for m in parsed_metrics)]
        units = [m[3] for m in parsed_metrics]
        table_rows = []
        for raw in data_rows:
            parts = raw.split(FIELD_SEPARATOR)
            date_str = parts[0]
            formatted_vals = [format_value(val, unit) for val, unit in zip(parts[1:], units)]
            table_rows.append([date_str, *formatted_vals])
        lines += ["", *format_table(headings, table_rows)]

    return "\n".join(lines)


def format_table(headings: list[str], rows: list[list[str]]) -> list[str]:
    if not rows:
        return []
    widths = [max(len(cell) for cell in column) for column in zip(headings, *rows)]
    return ["  " + "  ".join(cell.ljust(width) for cell, width in zip(row, widths)).rstrip() for row in [headings, *rows]]
