# LiveSplit.AverageResetChance

A LiveSplit component plugin that fixes the biggest problem with LiveSplit's **Average Segments** comparison: **survivorship bias**. Because Average Segments only averages completed segments, a runner who resets constantly on hard tricks looks artificially fast compared to a consistent runner.

This plugin computes **whole-run**, **per-segment**, and **per-section** (Subsplits) reset chances from your split history, displays them in a configurable layout component, and automatically appends the reset chance `%` inline **everywhere an average is displayed** in your LiveSplit layout.

## Preview

| Splits & Layout Components | Subsplits Section Headers |
| :---: | :---: |
| ![Splits and layout components showing inline reset percentages](docs/screenshot-layout.png) | ![Subsplits section header and subsplits showing reset percentages](docs/screenshot-subsplits.png) |

## Installation

1. Download `LiveSplit.AverageResetChance.dll` from the [latest release](https://github.com/9SonSteroids/LiveSplit.AverageResetChance/releases/latest).
2. Close LiveSplit.
3. Copy `LiveSplit.AverageResetChance.dll` into your LiveSplit `Components\` folder (e.g., `LiveSplit\Components\LiveSplit.AverageResetChance.dll`).
4. Open LiveSplit → right-click → **Edit Layout...** → **`+`** → **Information** → **Average Reset Chance**.

## Where Inline `%` Appears

When **"Show % everywhere an Average is displayed"** is enabled (default), the plugin automatically appends reset (or survival) chance `%` to any component currently showing `Average Segments`:

- **Splits / Subsplits**
  - Normal rows: per-segment, cumulative, or auto by column type
  - Subsplits section headers (`Header == true`): compounded section reset chance drawn cleanly on `TimeLabel` (never overlaps `LabelsList`)
  - Collapsed Subsplits sections: compounded section reset chance
  - Clean un-truncated vertical redraw pass prevents `...` ellipsis and column/name overlap
- **Current Comparison** (whole-run reset `%`)
- **Run Prediction** (whole-run before/after a run; remaining-run reset `%` while running)
- **Delta** & **Possible Time Save** (current segment reset `%`)
- **Previous Segment** (previous segment reset `%`)
- **Comparison Time** (whole-run reset `%`)
- **Detailed Timer** (comparison 1 & comparison 2 labels)
- **Any other `InfoTextComponent`-based plugin** exposing `Settings.Comparison`

Works regardless of whether this component is placed above or below your Splits in the layout. All `LogicComponent` plugins (including **Scriptable Auto Splitter**) are explicitly ignored and never wrapped.

## How Reset Chance Is Calculated

For each actual attempt (`id > 0`), the plugin determines the last segment reached and whether the attempt completed:
- Skipped splits still record an empty entry in LiveSplit's `SegmentHistory`, so skipped splits are **not** falsely counted as resets.
- Attempt IDs `<= 0` (historical imported entries) are excluded, matching LiveSplit's `AverageSegments` generator.
- Three calculation modes are available:
  1. **Weighted (default, `w = 0.75`)** — Exponential decay matching LiveSplit's `Average Segments` comparison so reset chances reflect current performance.
  2. **All Time** — Unweighted reset rate across all recorded attempts.
  3. **Recent N Attempts** — Unweighted reset rate over the last `N` attempts reaching each segment.
- **Cumulative**, **Remaining**, **Subsplits Section**, and **Weighted/Recent Whole-Run** reset chances use the survival product:
  `1 - prod(1 - r_j)`

## Settings

- **Calculation Mode**: Weighted (`w = 0.75`), All Time, or Recent N Attempts
- **Recent Attempts (N)**: Window size for Recent N mode (default `20`)
- **Component Display**: Whole Run & Current Segment, Whole Run Only, Current Segment Only, Remaining Run Only, or **Hidden (Inline Overlay Only)**
- **Splits Column Reset %**: Per Segment, Cumulative, or Auto by Column Type
- **Decimal Places**: `0`, `1`, or `2` (default `1`)
- **Show % everywhere an Average is displayed**: Toggle inline layout-wide augmentation on/off
- **Show finish/survival rate instead of reset chance**: Flip `r` to `1 - r`
- **Compact inline badge**: `(42.3%)` vs `(42.3% rst)`
- **Show Average time alongside % in this component**
- **Display label and value on two rows**

## Building from Source

```powershell
.\build.ps1
```

Place LiveSplit 1.8.37 binaries (`LiveSplit.Core.dll`, `UpdateManager.dll`, and `Components\*.dll` for tests) in `tools\LiveSplit\` (git-ignored). Builds cleanly with the built-in .NET Framework 4.8 C# compiler (`csc.exe`) into `bin\Release\LiveSplit.AverageResetChance.dll` (zero warnings, zero errors).

## License

[MIT](LICENSE)
