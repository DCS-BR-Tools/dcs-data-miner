# Extractor handoff

Updated: 2026-12-18

## Current state

The Windows .NET extractor scans and extracts selected DCS planes, helicopters,
vehicles, and ships. It exports either BriefingRoom JSON or raw JSON into a
new timestamped `DCSDataMinerExport-*` folder beneath the selected parent.
Files are written to a staging directory and the completed directory is
published only after all files have been written. The app does not modify a
BriefingRoom installation or back up data exports; review the package and move
it manually when ready.

The UI provides select-all/clear controls for Mods, DCS modules (including
Base game), and available unit categories. Manual unit scanning is optional;
export scans the current selection automatically if needed. The completed
export view has an **Open export folder** button.

BR exports group units under `Core/<module>` or `Mods/<module>`, using
`Core/BaseGame` for units with no module ID. BRInfo placeholders have empty
families/default flags. Curated operators are matched by exact type from the
legacy `UnitOperators.json` (Core) and `UnitOperatorsMods.json` (Mods)
catalogs, stored only in BRInfo, and serialized last. Unmatched operator data
is represented by `operators: {}` and flagged for review; do not invent
operator countries or dates.

Each package contains only the selected extraction, not a merge with existing
BriefingRoom files. Before replacing files in an existing module folder, merge
unrelated units and curated BRInfo that should be retained. Verify the
current BR files before replacing them; the user confirmed the package was
compatible with the BR loader and the reviewed move worked.

The raw snapshot schema is version `1`. The extractor does not currently export
map-dependent data, templates, DWE data, or MongoDB collections.

## Key files

- [`ExtractionSelection.razor`](Extractor/ExtractionSelection.razor): current
  selection, optional scan, export, progress, and Open folder UI.
- [`ModScanner.cs`](Extractor/ModScanner.cs): loaded-module discovery and
  source-path classification.
- [`UnitExtractor.cs`](Extractor/UnitExtractor.cs): DCS RPC extraction and
  sanitization.
- [`BriefingRoomProjection.cs`](Extractor/BriefingRoomProjection.cs): BR unit
  projections.
- [`OperatorCatalog.cs`](Extractor/OperatorCatalog.cs) and
  [`UnitExport.cs`](Extractor/UnitExport.cs): curated operator lookup and
  staged export writer.
- [`Program.cs`](Extractor.Tests/Program.cs): focused console regression
  checks.

## Verification

Latest focused checks:

```powershell
dotnet build Extractor\Extractor.csproj --no-restore -c Release
dotnet run --project Extractor.Tests\Extractor.Tests.csproj
```

Both pass; the Release build has zero warnings. A live DCS run extracted 220
units and verified projections. The user confirmed the latest timestamped
save, automatic scan flow, Open folder action, both formats, and BR loader/move
workflow all worked.

## Module inventory check

The latest live DCS scan reported 52 installation-relative module IDs with
unit data. Compared with the current
`briefing-room-for-dcs/DatabaseJSON/Units/Core` folders:

- No matching BR Core folder: `F-104 Assets by Aerges`, `Su-25 AI`.
- BR Core folders absent from this live scan: `Black Hawk Down Assets Pack`,
  `C-130-Assets`.

This is not a definitive official-module list: installation-relative paths can
include third-party mods installed inside DCS, and unloaded modules or modules
without unit data do not appear. BR's static `CORE_MODS` list also contains
support-only entries that do not need unit folders. The user confirmed the
follow-up module comparison is complete; there are no outstanding module gaps
from that check. No files in the BriefingRoom repository were changed by the
scan.

## Next steps

1. Harden/document end-user Pelican compatibility, licensing, installation
   lifecycle, and permissions.
2. Continue with maps/templates, DWE parity, and optional MongoDB only when
   those workflows are in scope.
3. Decide how to package or integrate the standalone extractor with BR after
   future data coverage is established.

## Worktree notes

Changes are uncommitted. The legacy scraper relocation is part of the existing
worktree and appears as deleted old paths plus the new `legacy` directory. Do
not revert or stage unrelated user changes. Do not edit the concurrently
changing BriefingRoom repository unless explicitly requested; export and review
packages separately.
