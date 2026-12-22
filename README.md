# Bambu Process Control — Phase 2

Local C# applications for comparing Bambu Studio 3MF project settings and restoring selected process overrides: a Windows WPF desktop utility and the original console application. Both use the same .NET 10 engine. No external NuGet packages, network services, telemetry, or cloud dependencies. `NuGet.Config` clears package sources for offline restores.

## Windows desktop application

Build on Windows with the .NET 10 SDK or newer and the .NET 10 Windows Desktop targeting pack installed. Run with the .NET 10 Windows Desktop runtime:

```powershell
dotnet run --project src/BambuProcessControl.Desktop -c Release
# Or launch the built executable:
.\src\BambuProcessControl.Desktop\bin\Release\net10.0-windows\BambuProcessControl.Desktop.exe
```

1. Browse to a source and target, or drop a 3MF onto either path field. Dropping two files sets source first, target second. Swap reverses the files and clears the previous comparison.
2. Compare. The summary cards show printer, nozzle diameter(s), recorded Studio version (`version`), process preset, layer height and process override count. Missing metadata is shown as “Not recorded.”
3. Search names, mapped labels, or complete values; choose a filter and sort any grid column. Every JSON parameter is loaded, including unchanged parameters and read-only machine, G-code, filament and unknown settings. Changed rows are pale blue and lost overrides amber; the status also describes the difference in text. Expand Parameter detail for complete arrays and decoded G-code strings. Grid previews are shortened; underlying values and reports are complete. The detail and verification panels expand one at a time and adapt to window height to preserve grid space.
4. Select individual eligible overrides, all lost process overrides, or all eligible value differences. Bulk selection adds to the current selection, independent of filters/search. Counts show selected parameters separately from actual value changes. A lost override with an identical value is selectable for metadata restoration. Import/export uses the CLI's JSON array of exact names. Invalid imports leave the previous selection intact.
5. Save Converted 3MF to a new path. The confirmation window lists every intended JSON change, including override metadata, with complete before/after details. Cancel writes nothing. After confirmation, archive work runs in the background. The engine verifies before publication, then the desktop workflow independently verifies the published archive again. The expanded verification panel reports every modified parameter; output buttons become available only after success.
6. Open the generated project or its folder. Review support filament slot assignments and re-slice in Bambu Studio before printing. The app preserves existing target slice data/G-code, which may be stale.

Search/filtering never changes selections, transfer scope or export scope. Full comparison CSV includes **all** parameter rows, including unchanged values, with Phase 1's `Parameter,SourceJson,DestinationJson` columns. Selected comparison CSV includes all selected rows, including metadata-only restoration candidates. The CLI's `compare` continues to export differing rows only. Verification text uses the Phase 1 `parameter: old -> new` lines and final `Verified ...` line. Failure reports can also be exported; failed outputs cannot be opened through the success buttons. All exports require unused filenames.

Only the existing reviewed process allowlist determines transfer permission; a key must also be an explicit source override and exist in both files. Category detection is conservative: reviewed process keys, recognizable machine/filament prefixes and a small list of known keys; other keys display as Other and remain read-only. Category labels never grant transfer permission. Human labels use an explicit mapping for known reviewed keys; unmapped keys retain their original JSON name without an invented label.

Editing either file path invalidates the comparison and selection. Inputs are held read-only while snapshots are captured and during conversion. If either archive has changed on disk since comparison, generation stops and requests a fresh comparison. Busy operations disable path changes, selection changes and conflicting commands; closing waits for completion. Progress messages describe reading, creation and verification stages; no simulated percentage is shown. Errors appear in a dialog and the status bar.

Window dimensions/maximized state and last source, target, output and report directories are stored only in `%LOCALAPPDATA%\BambuProcessControl\desktop.json`. No archives or selections are automatically written there. Preferences are optional: malformed/missing preferences fall back to defaults, and a preference-save failure does not affect archives. Delete that file to reset preferences.

## Architecture

- `src/BambuProcessControl.Core`: platform-neutral `net10.0` library. `Project` retains the Phase 1 ZIP/JSON engine, allowlist and verification. `ComparisonSession` provides complete comparison rows, summaries, filters, guarded selection, atomic selection import, preview and independently verified generation. No UI dependencies.
- `src/BambuProcessControl`: original `net10.0` CLI, with all existing commands and report formats retained.
- `src/BambuProcessControl.Desktop`: `net10.0-windows` WPF app using MVVM, `INotifyPropertyChanged`, `ICommand`, standard dialogs and `ICollectionView`. View code handles window preferences and drag/drop; processing and command state live in the view model. Dialogs/shell actions use an injectable interface.
- `tests/BambuProcessControl.Tests`: original Phase 1 tests plus shared model and selection tests.
- `tests/BambuProcessControl.Desktop.Tests`: Windows STA executable testing the actual WPF layout/bindings and view model workflow with scripted dialogs. It shows the test window offscreen and creates conversions in a temporary directory.

## Build and test

From the repository directory:

```powershell
dotnet build BambuProcessControl.sln -c Release
dotnet run --project tests/BambuProcessControl.Tests -c Release
# Also run the optional integration test against the supplied production files:
dotnet run --project tests/BambuProcessControl.Tests -c Release -- HRD003Rresaved.3mf HRD003Rx2d.3mf
# Windows WPF workflow tests, with synthetic fixtures or the production pair:
dotnet run --project tests/BambuProcessControl.Desktop.Tests -c Release
dotnet run --project tests/BambuProcessControl.Desktop.Tests -c Release -- HRD003Rresaved.3mf HRD003Rx2d.3mf
```

Tests use a dependency-free executable harness, print each result, and exit nonzero on failure. Run them with `dotnet run`, rather than `dotnet test`. Synthetic tests cover structural comparisons, array order/length, missing versus null, CSV quoting, selective copying, metadata-only restoration, unchanged inputs, preservation of binary/G-code entries and metadata, unsafe selections, malformed archives/JSON, output collisions, and detection of tampered outputs. The integration test expects the specific 26/3/23 override counts of these supplied files.

Shared tests also cover filter/search behavior, read-only selection enforcement, atomic selection import/export, metadata-only counts, complete reports, stale input detection, and identical CLI/desktop transfer results. Desktop tests exercise drag/drop, swap, command concurrency, six-column XAML layout, all-parameter visibility, hidden selections, CSV/selection/report exports, invalid import recovery, preview cancellation, independently verified generation, unchanged inputs, overwrite prevention, shell-action dispatch, failure reports, path invalidation, local preferences and WPF binding errors. Test-generated archives are removed afterward; the original production files are copied and never modified. The desktop test runner accepts an optional third argument specifying a new PNG path for a rendered main-window preview.

For a CLI-only build on other platforms, build `src/BambuProcessControl/BambuProcessControl.csproj` directly. The WPF projects and full solution require Windows desktop reference assemblies.

If the SDK cannot write to its default user home in a restricted environment, set a local home before running commands:

```powershell
$env:DOTNET_CLI_HOME = Join-Path $PWD '.dotnet-local'
```

## Commands

```powershell
dotnet run --project src/BambuProcessControl -c Release -- compare source.3mf target.3mf differences.csv
dotnet run --project src/BambuProcessControl -c Release -- plan source.3mf target.3mf selection.json
# Review/edit selection.json, then:
dotnet run --project src/BambuProcessControl -c Release -- transfer source.3mf target.3mf restored.3mf selection.json
dotnet run --project src/BambuProcessControl -c Release -- verify source.3mf target.3mf restored.3mf selection.json
```

Arguments containing spaces must be quoted. CSV, selection and transfer outputs must be new paths. Existing files, including either input, are never overwritten. Exit codes: 0 success/help, 1 operation failed, 2 invalid command syntax.

`compare` reads `Metadata/project_settings.config` from each ZIP archive and compares every top-level parameter using recursive JSON equality. Arrays are order-sensitive and compared in full, including nested objects and array lengths. Object property order is ignored. A missing property differs from explicit null, and strings differ from numbers. Each differing top-level parameter gets one CSV row with complete source/target JSON; `<missing>` denotes an absent property. CSV is UTF-8 with BOM and uses quoted fields with escaped quotes. It includes machine/filament/G-code differences for inspection, without transferring them. Import the CSV as text if viewing untrusted input in a spreadsheet.

`plan` reads the semicolon-separated process override names in `different_settings_to_system[0]`. It writes source override names absent from the target's override list, even when their values already match. It prints old/new values, and fails without writing a selection if an unknown or blocked name appears. It does not change either archive. To transfer an override already present in the target, add its exact name to the selection manually. Example selection:

```json
["enable_support", "sparse_infill_density", "wall_loops"]
```

`transfer` accepts only selected names that are in both the source process override list and the reviewed process allowlist in `Project.cs`. A name must have a value in both projects. Unknown settings fail closed; future process parameters require an allowlist review. Empty or duplicate selections fail. Complete JSON values, including arrays, are copied without type conversion or merging array elements.

The target's existing process override names are retained and selected missing names are appended once. Other elements of `different_settings_to_system` remain unchanged. Already-present override metadata stays untouched if no names need adding. The CLI reports every modified parameter, including the full old/new override metadata. Selected values that already match do not count as value changes.

Machine parameters, G-code, post-processing commands and filament profiles are excluded by the process allowlist. `support_filament` and `support_interface_filament` are process assignments to existing target filament slots; they do not copy profiles. Check those slot assignments in Bambu Studio when moving between machines.

## Archive safety and verification

The tool copies the target archive to a temporary sibling file, replaces only its settings entry, closes it, then verifies the result before publishing to a new output path. A failed transfer removes its temporary file. Verification requires exact expected JSON settings, the same ZIP entry names, unchanged entry timestamps/external attributes, and matching lengths and SHA-256 content hashes for every other entry. Duplicate ZIP entry names and duplicate JSON property names are rejected. SHA-256 is used solely for content integrity comparison.

`verify` repeats these checks independently using the original source, original target and selection file. ZIP compression/layout and settings JSON whitespace may change; all other entries retain their uncompressed bytes. No entries are extracted to disk. This is archive/settings verification, not validation of print suitability or Bambu Studio's slicer behavior. Reopen and re-slice the output in Bambu Studio before printing; existing target slice data/G-code is preserved and may be stale after changes. Per-object and per-plate settings outside this JSON entry are preserved and may take precedence over project settings.

## Supplied H3C → X2D case

The source `HRD003Rresaved.3mf` contains 26 process override names. `HRD003Rx2d.3mf` retains `bottom_shell_thickness`, `top_shell_thickness` and `wall_loops`. There are **23** lost overrides, rather than the initially expected 22; restoring all 23 was confirmed. All 23 values differ. Restoring them produces 24 modified JSON parameters: 23 settings plus `different_settings_to_system`. The output has all 26 override names.

The confirmed selection is also included in [examples/production-selection.json](examples/production-selection.json). The full source/target comparison contains 257 differing parameters; only the 23 selected process values are transferred.

Artifacts generated locally:

- `artifacts/production-selection.json`: the explicit 23-name selection.
- `artifacts/source-vs-x2d.csv`: all source/target configuration differences.
- `artifacts/HRD003Rx2d-restored.3mf`: verified X2D project with the selected overrides restored.
- `artifacts/production-modified.csv`: every changed parameter relative to the original X2D project.
- `artifacts/production-verification.txt`: independent verification and all modified values.

To reproduce in a fresh output directory (all output paths must be unused):

```powershell
New-Item -ItemType Directory -Path artifacts
dotnet run --project src/BambuProcessControl -c Release -- compare HRD003Rresaved.3mf HRD003Rx2d.3mf artifacts/source-vs-x2d.csv
dotnet run --project src/BambuProcessControl -c Release -- plan HRD003Rresaved.3mf HRD003Rx2d.3mf artifacts/production-selection.json
dotnet run --project src/BambuProcessControl -c Release -- transfer HRD003Rresaved.3mf HRD003Rx2d.3mf artifacts/HRD003Rx2d-restored.3mf artifacts/production-selection.json
dotnet run --project src/BambuProcessControl -c Release -- compare HRD003Rx2d.3mf artifacts/HRD003Rx2d-restored.3mf artifacts/production-modified.csv
dotnet run --project src/BambuProcessControl -c Release -- verify HRD003Rresaved.3mf HRD003Rx2d.3mf artifacts/HRD003Rx2d-restored.3mf artifacts/production-selection.json
```

Input and generated 3MF archives, the local `artifacts/` directory and the local SDK home are ignored by Git. Keep original production files separately backed up.
