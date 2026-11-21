This is a short test of the new `csai build_network` curve, elevation, bridge, tunnel, and visual preview features. Do NOT actually build anything permanently, zone, bulldoze, change taxes/budgets, or advance time — use `--preview` for every `build_network` call so the city is left untouched.

1. Read `csai build_network --help` and find an existing road end in the city using `csai find`.
2. Preview a smooth curved Two-Lane Road extending from that road end using `--bend X Z --preview --out curve-preview.png`, then open and inspect the saved PNG.
3. Preview a sloped ramp (`--start-elevation 0 --end-elevation 12`) OR a high bridge (`--elevation 36`) using `--preview --out bridge-preview.png`, then open and inspect the saved PNG.
4. Preview a tunnel entrance (`--start-elevation 0 --end-elevation -12`) using `--preview --out tunnel-preview.png`, then open and inspect the saved PNG.
5. Also run two quick text-only `--preview` checks (without `--out`) to confirm refusal messages: one invalid elevation (such as `-6` or `+72`, or elevating a Water Pipe) and one too-steep slope or sharp turn.
6. Report what you saw in each preview image, what the text outputs reported, and anything confusing or awkward about these flags or visuals.
