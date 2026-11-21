from collections import defaultdict

FIELD_SEPARATOR = "\t"


def format_cents(cents: int) -> str:
    sign = "-" if cents < 0 else ""
    return f"{sign}₡{abs(cents) / 100:,.2f}"


def format_signed_cents(cents: int) -> str:
    if cents > 0:
        return f"+₡{cents / 100:,.2f}"
    if cents < 0:
        return f"-₡{abs(cents) / 100:,.2f}"
    return "₡0.00"


def format_signed_whole(cents: int) -> str:
    amount = round(cents / 100)
    if amount > 0:
        return f"+₡{amount:,}"
    if amount < 0:
        return f"-₡{abs(amount):,}"
    return "₡0"


def format_economy(answer: dict, details: bool) -> str:
    sections = [
        summary_lines(answer),
        money_section("Income (per week)", answer["income_rows"], answer["total_income_cents"]),
        money_section("Expenses (per week)", answer["expense_rows"], answer["total_expenses_cents"]),
        taxes_section(answer),
        budgets_section(answer),
        loans_section(answer),
    ]
    if details and answer["detail_rows"]:
        sections += detail_sections(answer["detail_rows"])
    return "\n\n".join("\n".join(section) for section in sections if section)


def summary_lines(answer: dict) -> list[str]:
    return [
        "Economy (weekly figures in ₡/week)",
        f"  Money: {format_cents(answer['money_cents'])}",
        f"  Cashflow: {format_signed_cents(answer['cash_delta_cents'])}/week",
        f"  Income: {format_cents(answer['total_income_cents'])}/week",
        f"  Expenses: {format_cents(answer['total_expenses_cents'])}/week",
    ]


def money_section(title: str, rows: list[str], total_cents: int) -> list[str]:
    parsed = [row.split(FIELD_SEPARATOR) for row in rows]
    table_rows = [[label, format_cents(int(cents))] for label, cents in parsed]
    table_rows.append(["Total", format_cents(total_cents)])
    return [title, *format_table(["category", "per week"], table_rows)]


def taxes_section(answer: dict) -> list[str]:
    if not answer["taxes_unlocked"]:
        return [f"Taxes (locked: {answer['taxes_lock'] or 'not unlocked yet'})"]
    rows = []
    for raw in answer["tax_rows"]:
        name, rate, unlocked, lock_hint = raw.split(FIELD_SEPARATOR)
        status = "unlocked" if unlocked == "1" else f"locked ({lock_hint})" if lock_hint else "locked"
        rows.append([name, f"{rate}%", status])
    return ["Taxes (1% to 29%)", *format_table(["zone", "rate", "status"], rows)]


def budgets_section(answer: dict) -> list[str]:
    if not answer["budget_unlocked"]:
        return [f"Budgets (locked: {answer['budget_lock'] or 'not unlocked yet'})"]
    rows = []
    for raw in answer["budget_rows"]:
        name, day, night, expense, unlocked, lock_hint = raw.split(FIELD_SEPARATOR)
        budget = f"{day}%" if day == night else f"{day}% day / {night}% night"
        status = "unlocked" if unlocked == "1" else f"locked ({lock_hint})" if lock_hint else "locked"
        rows.append([name, budget, format_cents(int(expense)), status])
    return ["Budgets (50% to 150%)", *format_table(["service", "budget", "cost/week", "status"], rows)]


def loans_section(answer: dict) -> list[str]:
    if not answer["loans_unlocked"]:
        return [f"Loans (locked: {answer['loans_lock'] or 'not unlocked yet'})"]
    rows = []
    for raw in answer["loan_rows"]:
        slot, bank, state, amount, interest, length, weekly, total_or_left, weeks_left, can_repay, lock_hint = raw.split(FIELD_SEPARATOR)
        if state == "locked":
            info = f"locked ({lock_hint})" if lock_hint else "locked"
        elif state == "active":
            repay = "can repay now" if can_repay == "1" else "not enough cash to repay now"
            info = (f"active: {format_cents(int(total_or_left))} left to pay off, "
                    f"{format_cents(int(weekly))}/week, {weeks_left} weeks left ({repay})")
        else:
            info = (f"available: {format_cents(int(amount))} at {interest}% for {length} weeks "
                    f"({format_cents(int(weekly))}/week, total {format_cents(int(total_or_left))})")
        rows.append([slot, bank, info])
    return ["Loans", *format_table(["slot", "bank", "details"], rows)]


def detail_sections(detail_rows: list[str]) -> list[list[str]]:
    grouped: dict[str, list[tuple[str, int, int]]] = defaultdict(list)
    for raw in detail_rows:
        section, label, income, expense = raw.split(FIELD_SEPARATOR)
        grouped[section].append((label, int(income), int(expense)))

    sections = []
    for title, items in grouped.items():
        if title == "Public Transport":
            rows = [
                [label, format_cents(inc), format_cents(exp), format_signed_cents(inc - exp)]
                for label, inc, exp in items
            ]
            sections.append([f"{title} (details)", *format_table(["mode", "income", "expenses", "profit"], rows)])
        else:
            rows = [[label, format_cents(inc)] for label, inc, _ in items]
            sections.append([f"{title} (details)", *format_table(["breakdown", "income/week"], rows)])
    return sections


def format_table(headings: list[str], rows: list[list[str]]) -> list[str]:
    widths = [max(len(cell) for cell in column) for column in zip(headings, *rows)]
    return ["  " + "  ".join(cell.ljust(width) for cell, width in zip(row, widths)).rstrip() for row in [headings, *rows]]
