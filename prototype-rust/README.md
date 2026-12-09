# VisualDataDiff: Rust prototype (evaluation only)

This is a throwaway-quality prototype built to answer two questions:

1. Is a Rust/egui version much faster?
2. How much work is a hand-rolled grid?

It does not replace the C# app.

## Build and run

```bash
cd prototype-rust
cargo build --release
./target/release/gen --rows 200000 --cols 40 --out ../samples/large200k
./target/release/vdd-proto ../samples/large200k/left.csv ../samples/large200k/right.csv --key id
```

| Flag | Effect |
|---|---|
| `--key a,b` | Key column(s) for matching rows |
| `--ignore-case`, `--trim` | Comparison rules |
| `--bench-only` | Print load and diff timings, then exit |
| `--auto-scroll` | Start with the auto-scroll benchmark on |
| `--exit-after N` | Print frame-time percentiles to stderr, then quit after N seconds |

What's included:
- Shared-scroll side-by-side grid
- Real-font column auto-width
- Drag-resizable columns (both sides together)
- Click and keyboard cell navigation (arrows, PgUp/PgDn, Home/End, Ctrl+Home/End)
- "Only rows with differences" and "Hide identical columns" filters
- Diff and orphan highlighting with the C# app's colors

## Measured (this machine, release build)

| Dataset (per side) | Load both CSVs | Diff | CPU per frame while auto-scrolling 3 rows/frame + sideways | Frame rate |
|---|---|---|---|---|
| 50k rows × 31 cols (20 MB) | 48 ms | 39 ms | – | – |
| 200k rows × 41 cols (106 MB) | 243 ms | 255 ms | avg 0.91 ms, p99 1.44 ms | locked to vsync (60 fps) |

Frame cost depends on the number of visible cells, not the dataset size. Loading 200k × 41 × 2 sides keeps about 320 MB of cell data: each table is one string arena plus a `u32` offset per cell.

## C# baseline (to fill in)

The C# app has no command-line entry point, so measure it by hand on the same files:

1. `dotnet run -c Release`
2. Drag `samples/large200k/left.csv` and `right.csv` onto the window, set `id` as the Key, and Compare. Note the time and the working set in Task Manager.
3. Drag the vertical scrollbar quickly, hold PageDown, and scroll horizontally. Compare against `--auto-scroll` here.

## Size of the hand-rolled grid

`src/grid.rs` is about 420 lines. It covers virtualized painting, shared scroll, custom scrollbars, column resize, selection, keyboard navigation and hatching. The whole prototype is about 940 lines plus the 130-line data generator. That was much less work than expected, because a read-only, single-line-text grid only needs a fraction of a general grid's features.

## Not ported (remaining work for a full rewrite)

The C# app is about 4.3k lines. A full rewrite would still need these, roughly in order of effort:

- **Column Setup:** column remapping with fuzzy matching (`ColumnMatcher` / FuzzySharp → `strsim`), plus per-column Key/Ignored/Normal and case/trim rules.
- **Search:** substring/regex, per-column counts, cascading include checkboxes.
- **Pivoted row view:** next/prev navigation, skipping orphans.
- **Excel loading:** via `calamine`.
- **Delimiter/quote Configure wizard:** with a live preview and delimiter sniffing.
- **Drag-and-drop loading:** and the source-type pickers.
- **Packaging and CI:** replace the .NET release workflow.

Each of these is ordinary form-style UI, which is easy in egui but less polished out of the box than Avalonia/Fluent: no native-looking combo boxes, theming or accessibility.
