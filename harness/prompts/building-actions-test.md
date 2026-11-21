This is a short test of `csai switch_building`, `csai empty_building`, and `csai relocate_building`. Do NOT build, zone, bulldoze, change taxes/budgets, or advance time, and restore any building you turn off back to its original state.

1. Check `--help` for `switch_building`, `empty_building`, and `relocate_building`.
2. Find a service building in the city (for example via `csai problems` or `csai find`), turn it off with `csai switch_building`, confirm the change with `csai inspect`, and then turn it back on.
3. Preview relocating a service building to a nearby clear spot AND to a blocked spot (such as on top of a road) using `csai relocate_building --preview`. Do NOT actually move it.
4. Try `csai empty_building start` on a non-emptiable service building to verify the refusal message.
5. Report what happened at each step and anything confusing or awkward about these commands.
