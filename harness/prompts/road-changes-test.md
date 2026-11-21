This is a short test of the new road-change commands: `csai upgrade_network`, `csai reverse_road`, `csai inspect --junction`, `csai set_junction`, and `csai priority_road`. Do NOT zone, change taxes/budgets, or advance time, and leave the city restored to its starting state when finished (use `--preview` for upgrades on existing city streets, and undo any junction/priority-road toggles you test).

1. Read `--help` for `upgrade_network`, `reverse_road`, `set_junction`, and `priority_road`.
2. Find an existing road line and a 3-way or 4-way road junction in the city using `csai find`.
3. Preview widening that road line to `Four-Lane Road` using `csai upgrade_network "Four-Lane Road" --line ID --preview --out upgrade-preview.png`, then open and inspect the saved PNG. Do NOT actually widen it.
4. Try `csai reverse_road` on a two-way road segment to verify the refusal message.
5. Inspect the junction with `csai inspect --junction ID`. Then test `csai set_junction`:
   - Turn traffic lights ON, and try placing a stop sign on one leg while lights are on (verify the refusal).
   - Enable Priority Road on one of the named streets meeting at that junction (`csai priority_road on ...`) and verify the signalized-junction warning.
   - Turn traffic lights OFF, verify the junction state, then disable Priority Road (`csai priority_road off ...`) and restore the junction back to its original state.
6. Verify with `csai inspect --junction ID` that the junction is back to its starting state, and report what worked plus anything confusing or awkward about these commands.
