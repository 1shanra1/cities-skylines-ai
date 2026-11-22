This is a short test of the new district, policy, and industrial specialization commands: `csai districts`, `csai inspect --district`, `csai paint_district`, `csai erase_district`, `csai rename_district`, `csai policies`, `csai set_policy`, and `csai set_specialization`. Do NOT zone, change taxes/budgets, or advance time, and erase every district you paint and restore every policy and specialization you toggle before finishing.

1. Read `--help` for `districts`, `paint_district`, `erase_district`, `rename_district`, `policies`, `set_policy`, `set_specialization`, and `inspect`.
2. Take a natural resources picture with `csai look --view natural_resources --out resources-check.png`, check `csai districts`, and list available policies with `csai policies`.
3. Preview and paint two districts on owned land:
   - One rectangle (`--from X Z --to X Z --name "Test Farms"`) covering an industrial or zoned area (use `--preview` first).
   - One circle (`--at X Z --radius ...`) or brush stroke (`--from X Z --to X Z --radius ...`) covering a second neighborhood.
4. Rename the second district with `csai rename_district`, verify the updated list with `csai districts`, and check `csai look --view districts --out districts-check.png` to inspect your painted districts visually.
5. Set an industrial specialization (`farming` or `forestry`) on `"Test Farms"` with `csai set_specialization`, and verify it appears in both `csai policies --district "Test Farms"` and `csai inspect --district "Test Farms"`.
6. Toggle one city-wide policy on with `csai set_policy`, toggle one per-district policy on one of your districts, and test taxation mutual exclusion by turning on a tax-raise policy and then turning on its opposing tax-relief policy on the same scope to confirm the opposite is automatically turned off.
7. Run `csai inspect --district REF` on both districts, then find a building inside one of your districts (`csai buildings --centre X Z --width 200` or `--zoned`) and run `csai inspect --building ID` to verify its `District:` readout.
8. Clean up: turn off every policy you enabled (city-wide and per-district), clear the industrial specialization back to `none`, delete both districts with `csai erase_district`, verify `csai districts` shows zero districts and `csai policies` matches the original state, and report what worked plus anything confusing or awkward about these commands.
