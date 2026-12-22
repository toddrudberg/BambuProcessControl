# Bambu Process Control — Phase 1

Local C# console application for comparing Bambu Studio 3MF project settings and restoring selected process overrides. Requires the .NET 10 runtime and a .NET SDK 10 or newer to build. Uses only standard .NET libraries; no NuGet packages or network services. `NuGet.Config` clears package sources for offline restores.

## Build and test

From the repository directory:

```powershell
dotnet build BambuProcessControl.sln -c Release
dotnet run --project tests/BambuProcessControl.Tests -c Release
# Also run the optional integration test against the supplied production files:
dotnet run --project tests/BambuProcessControl.Tests -c Release -- HRD003Rresaved.3mf HRD003Rx2d.3mf
```

Tests use a dependency-free executable harness, print each result, and exit nonzero on failure. Run them with `dotnet run`, rather than `dotnet test`. Synthetic tests cover structural comparisons, array order/length, missing versus null, CSV quoting, selective copying, metadata-only restoration, unchanged inputs, preservation of binary/G-code entries and metadata, unsafe selections, malformed archives/JSON, output collisions, and detection of tampered outputs. The integration test expects the specific 26/3/23 override counts of these supplied files.

If the SDK cannot write to its default user home in a restricted environment, set a local home before running commands:

```powershell
$env:DOTNET_CLI_HOME = Join-Path $PWD '.dotnet-local'
```

## Commands

```powershell
dotnet run --project src/BambuProcessControl -c Release -- compare source.3mf destination.3mf differences.csv
dotnet run --project src/BambuProcessControl -c Release -- plan source.3mf destination.3mf selection.json
# Review/edit selection.json, then:
dotnet run --project src/BambuProcessControl -c Release -- transfer source.3mf destination.3mf restored.3mf selection.json
dotnet run --project src/BambuProcessControl -c Release -- verify source.3mf destination.3mf restored.3mf selection.json
```

Arguments containing spaces must be quoted. CSV, selection and transfer outputs must be new paths. Existing files, including either input, are never overwritten. Exit codes: 0 success/help, 1 operation failed, 2 invalid command syntax.

`compare` reads `Metadata/project_settings.config` from each ZIP archive and compares every top-level parameter using recursive JSON equality. Arrays are order-sensitive and compared in full, including nested objects and array lengths. Object property order is ignored. A missing property differs from explicit null, and strings differ from numbers. Each differing top-level parameter gets one CSV row with complete source/destination JSON; `<missing>` denotes an absent property. CSV is UTF-8 with BOM and uses quoted fields with escaped quotes. It includes machine/filament/G-code differences for inspection, without transferring them. Import the CSV as text if viewing untrusted input in a spreadsheet.

`plan` reads the semicolon-separated process override names in `different_settings_to_system[0]`. It writes source override names absent from the destination's override list, even when their values already match. It prints old/new values, and fails without writing a selection if an unknown or blocked name appears. It does not change either archive. To transfer an override already present in the destination, add its exact name to the selection manually. Example selection:

```json
["enable_support", "sparse_infill_density", "wall_loops"]
```

`transfer` accepts only selected names that are in both the source process override list and the reviewed process allowlist in `Project.cs`. A name must have a value in both projects. Unknown settings fail closed; future process parameters require an allowlist review. Empty or duplicate selections fail. Complete JSON values, including arrays, are copied without type conversion or merging array elements.

The destination's existing process override names are retained and selected missing names are appended once. Other elements of `different_settings_to_system` remain unchanged. Already-present override metadata stays untouched if no names need adding. The CLI reports every modified parameter, including the full old/new override metadata. Selected values that already match do not count as value changes.

Machine parameters, G-code, post-processing commands and filament profiles are excluded by the process allowlist. `support_filament` and `support_interface_filament` are process assignments to existing destination filament slots; they do not copy profiles. Check those slot assignments in Bambu Studio when moving between machines.

## Archive safety and verification

The tool copies the destination archive to a temporary sibling file, replaces only its settings entry, closes it, then verifies the result before publishing to a new output path. A failed transfer removes its temporary file. Verification requires exact expected JSON settings, the same ZIP entry names, unchanged entry timestamps/external attributes, and matching lengths and SHA-256 content hashes for every other entry. Duplicate ZIP entry names and duplicate JSON property names are rejected. SHA-256 is used solely for content integrity comparison.

`verify` repeats these checks independently using the original source, original destination and selection file. ZIP compression/layout and settings JSON whitespace may change; all other entries retain their uncompressed bytes. No entries are extracted to disk. This is archive/settings verification, not validation of print suitability or Bambu Studio's slicer behavior. Reopen and re-slice the output in Bambu Studio before printing; existing destination slice data/G-code is preserved and may be stale after changes. Per-object and per-plate settings outside this JSON entry are preserved and may take precedence over project settings.

## Supplied H3C → X2D case

The source `HRD003Rresaved.3mf` contains 26 process override names. `HRD003Rx2d.3mf` retains `bottom_shell_thickness`, `top_shell_thickness` and `wall_loops`. There are **23** lost overrides, rather than the initially expected 22; restoring all 23 was confirmed. All 23 values differ. Restoring them produces 24 modified JSON parameters: 23 settings plus `different_settings_to_system`. The output has all 26 override names.

The confirmed selection is also included in [examples/production-selection.json](examples/production-selection.json). The full source/destination comparison contains 257 differing parameters; only the 23 selected process values are transferred.

Artifacts generated locally:

- `artifacts/production-selection.json`: the explicit 23-name selection.
- `artifacts/source-vs-x2d.csv`: all source/destination configuration differences.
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
