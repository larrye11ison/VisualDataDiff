# VisualDataDiff

**A fast, keyboard-driven, side-by-side data comparison tool for spreadsheets.**

Load two tabular data sources, match rows by key column(s), and see exactly what's different, what's missing, and where — rendered in two side-by-side grids that stay perfectly aligned even when the two sides don't have identical column widths, row counts, or row order.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Avalonia UI](https://img.shields.io/badge/Avalonia_UI-12-8A2BE2)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-informational)

---

## Why

Diffing two spreadsheets by eye is tedious and error-prone — rows get reordered, a handful of columns actually matter, and "different" isn't always what it looks like (trailing whitespace, case differences, reformatted numbers). VisualDataDiff handles the matching and highlighting so you can focus on what actually changed.

## Features

### Flexible source loading
- Load Excel (`.xls`/`.xlsx`) or delimited text — CSV, TSV, pipe-delimited, or any other consistently-separated format — and mix and match: the left and right sides don't need to be the same type. Delimited text parsing uses [CsvHelper](https://joshclose.github.io/CsvHelper/) for full RFC 4180 compliance (quoted fields, embedded delimiters and newlines, escaped quotes). A **Configure** wizard — similar to Excel's Text Import Wizard — lets you customize the delimiter and quote/literal character, with a live preview of how the file parses.
- **Drag and drop** files straight onto the window instead of using the file picker: drop two at once to fill both sides and compare immediately, or drop one onto either grid to fill just that side. `.xlsx`/`.xls`/`.csv` are trusted by extension; anything else is sniffed for tab- or pipe-delimited structure. If the delimiter can't be confidently detected, the file is still loaded as delimited text and the Configure wizard opens automatically so you can finish the setup by hand.

### Smart comparison
- **Key-based row matching** — designate one or more columns as the match key; rows are paired up regardless of order, with duplicates handled via first-in/first-out matching per key.
- **Per-column comparison rules** — mark columns as `Key`, `Ignored`, or `Normal`, independently toggle case-sensitivity and leading/trailing whitespace trimming.
- **Orphan detection** — rows that exist on only one side are clearly flagged rather than silently dropped or misaligned.

### Built to actually look at
- **Two grids that cannot drift apart.** Both panes draw from one shared scroll position, one set of column widths and one active cell. Scroll or resize a column on either side and the other side moves with it. Column widths are measured in the real font across *both* sides' content, so column *N* lines up pixel-for-pixel however different the underlying data is.
- **Consistent highlighting** — real differences, missing-side placeholders (hatched pattern), and identical cells are all styled from one central place, so the visual language stays consistent as the app evolves.
- **Row and column visibility filters** — show only rows with differences, only orphans, only left/right orphans; hide columns that are identical (optionally except key columns) or explicitly ignored.
- **Excel-style active cell navigation** — click a cell or arrow around with the keyboard (`↑ ↓ ← →`, `Home`, `End`, `Page Up`, `Page Down`) and the active cell is mirrored across both grids, auto-scrolling either grid as needed to keep it in view.

### Pivoted row view
Need to inspect one record closely instead of scanning a wide table? Double-click a row (or hit `Enter` with a cell focused) to flip that row 90 degrees into a full-window, column-per-line view with left/right values side by side. By default it only shows columns that actually differ plus your key columns — flip a switch to see everything. Navigate to the next/previous row with on-screen buttons or `↑`/`↓`, optionally skipping orphan rows so you only stop on rows that exist on both sides. `Esc` (or the row/column filters) puts you right back where you left off, focus and all.

### Search
Hit the **Search** button or `Ctrl+F` to look for a value across the entire comparison — plain substring or regex, with an optional case-sensitivity toggle. Results are broken down per column with left/right/total match counts, and a cascading set of checkboxes (including a select-all "ALL" row) lets you include or exclude individual columns from what counts as a result. Browse matches one at a time in the pivoted row view, where every matching cell gets a green outline — kept independent of the existing difference highlighting, so a cell that's both different *and* a match shows both cues at once.

### Performance
The side-by-side grid is custom-drawn (`Views/Controls/DiffGridPane.cs`). Each frame paints only the visible cells, straight from the diff result: no per-cell controls, templates or view models. Scrolling cost depends on how many cells are on screen, not how big the file is.

Measured with the built-in scroll benchmark (Release build, auto-scrolling 3 rows per frame plus sideways):

| Dataset (per side) | Load + compare | Memory | Scrolling |
|---|---|---|---|
| 50k rows × 31 columns | 1.3 s | 0.5 GB | ~55 fps |
| 200k rows × 41 columns | 4.7 s | 1.7 GB | ~57 fps |

To reproduce:
1. Generate a dataset pair with `prototype-rust`'s `gen` tool.
2. Run `set VDD_BENCH_SCROLL=10` and then `VisualDataDiff left.csv right.csv`.

The report is written to `%TEMP%\vdd-bench.txt`.

## Getting started

**Prerequisites:** [.NET 10 SDK](https://dotnet.microsoft.com/download)

```bash
git clone https://github.com/larrye11ison/VisualDataDiff.git
cd VisualDataDiff
dotnet run
```

You can also pass two files on the command line (`dotnet run -- left.csv right.csv`). They load exactly as if you had dropped them on the window.

### Basic workflow

1. Pick a **Source Type** (Excel or Delimited Text) and **Setup Source** for both the Left and Right panes — or skip this and just drag and drop one or two files onto the window instead. Delimited text sources get a **Configure...** button for setting the delimiter and quote character.
2. Hit **Load + Compare**.
3. Click a column to configure its role (`Key`/`Ignored`/`Normal`) and comparison rules, then **Recompare with current column options** — no need to reload the files.
4. Use the **Row Visibility** and **Column Visibility** controls to zero in on what matters.
5. Double-click any row for a focused, pivoted side-by-side view of just that record.

## Architecture

A straightforward MVVM app with a pluggable data-source abstraction — Excel and delimited text are the two implementations so far, but the diff engine and UI don't know or care where rows come from.

```
Models/          Plain data types: TabularDataSet, DiffResult, DiffRow/DiffCell, comparison rules
Services/        ITabularDataSource + Excel/DelimitedText implementations, IDataDiffEngine + DataDiffEngine
ViewModels/      MainWindowViewModel and friends (CommunityToolkit.Mvvm)
Views/           MainWindow.axaml — the two-grid layout and pivot overlay
Views/Controls/  DiffGridPane + DiffGridState — the custom-drawn side-by-side grid and its shared state
tests/           Headless UI tests for the grid (Avalonia.Headless + xUnit)
Utilities/       Shared helpers (cell-state factory, batched observable collection, column naming, delimiter sniffing)
```

Adding a new source type (a database query, an API) means implementing `ITabularDataSource` — the comparison engine and UI work unchanged.

## Tech stack

- [Avalonia UI](https://avaloniaui.net/) 12 — cross-platform .NET UI framework
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) — MVVM source generators
- [ExcelDataReader](https://github.com/ExcelDataReader/ExcelDataReader) — `.xls`/`.xlsx` parsing
- [CsvHelper](https://joshclose.github.io/CsvHelper/) — RFC 4180-compliant delimited text parsing
- .NET 10
