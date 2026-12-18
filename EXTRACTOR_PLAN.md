# Local DCS data extractor plan

## Goal

Build a user-friendly Windows .NET application in this repository that extracts
DCS data locally for BriefingRoom contributors and advanced data users. Users
should be able to extract a specific installed mod without understanding
MongoDB, Node.js, Lua, or the current miner's configuration.

The existing JavaScript miner remains available as a reference and for current
workflows while the replacement is developed incrementally. This is a plan,
not a description of a finished application.

## Current status (2026-12-18)

The Windows extractor scans and extracts planes, helicopters, vehicles, and
ships, then exports either raw JSON or a BriefingRoom package to a new
timestamped folder under the selected parent. Manual unit scanning is
optional; export scans the current selection automatically if needed. The
completed package is published from a staging directory only after all files
have been written. The app does not write into a BriefingRoom installation.

The UI supports selecting or clearing all Mods, DCS installation modules
(including Base game), and available unit categories. It includes progress,
unit review, an Open export folder button, and actionable warnings. BR exports
put curated operators in BRInfo using exact type matches from the legacy Core
and Mods operator catalogs. Unknown operators are represented by an empty map
and flagged for review; the operators property is serialized last. Operator
fields are not written into unit JSON.

The Release build and focused extractor checks pass. Live extraction of 220
units and both output projections were verified. The user has since confirmed
that the latest desktop workflow, both export formats, folder opening,
BriefingRoom loader compatibility, and moving the reviewed package into BR all
worked. The module-folder comparison was also completed; no module
reconciliation remains open.

The live DCS comparison found 52 installation-relative module IDs with unit
data. Its initial folder comparison flagged `F-104 Assets by Aerges` and
`Su-25 AI`; the user confirmed the follow-up comparison is complete. This is
not an official module inventory: installation paths can include third-party
mods and only loaded modules with unit data appear.

## Shared user journey

```mermaid
flowchart LR
    A[Guided setup] --> B[Connect and check DCS]
    B --> C[Choose modules, categories and output]
    C --> D[Scan selection if needed]
    D --> E[Extract, normalize and project]
    E --> F[Write isolated staged export]
    F --> G[Review and move when ready]
    G --> H[BriefingRoom JSON]
    G --> I[Raw JSON snapshot]
    G --> J[Optional MongoDB]
```

The guided setup and extraction experience should be common to both a future
BriefingRoom-facing mode and the advanced miner. Advanced outputs and options
should not be required for ordinary contributors.

### 1. Guided setup and connection

- Detect DCS installations and Saved Games profiles, with manual selection and
  support for multiple installations.
- Check the required Pelican communication components, hooks, DCS version,
  permissions, and connection status. Explain what is missing and how to fix it.
- When the connection check succeeds, hide the remaining setup and
  troubleshooting steps: the connection is already working. Keep the mission
  check visible; when it passes, skip to the page for choosing what to extract
  and where to save it.
- Offer explicit install, repair, and removal actions; show affected paths,
  preserve existing user files, and back up anything the tool must change.
- Explain when DCS must be restarted or a mission must be running. Map
  extraction may require a mission on each selected theater.
- Verify the actual installation steps, compatibility, and redistribution
  rights for Pelican and the hooks before promising automatic installation.

### 2. Choose what to extract

- Choose the data to extract and an existing parent folder for exports. Each
  successful export is placed in its own timestamped folder.
- Allow selection of base DCS content, individual installed mods, unit
  categories, and supported map-specific data.
- Discover available modules and display the detected DCS profile and
  version. Identify uncertain ownership rather than silently assigning content
  to the wrong mod; allow the user to review or correct it.
- Query loaded DCS unit metadata to list mod candidates above a collapsed DCS
  installation section, with separate selections based on source paths. Let users
  select modules and unit categories, then optionally scan and review the
  matching units. If skipped, export performs the scan automatically. Include a
  Base game selection in the DCS section for units without a module ID. Provide
  select-all and clear controls for Mods, DCS modules (including Base game),
  and available categories. Do not scan mod folders.
  Report missing or uncertain ownership rather than claiming the list is
  complete or all remaining candidates are third-party.
- Make dependencies and expected work visible: for example, which selections
  require a running mission and which map is active.

### 3. Extract and process

```text
DCS Lua: select -> gather -> sanitize -> return JSON
   .NET: normalize -> project -> validate -> report -> stage -> publish
```

- Start with predefined Lua extraction queries, not unrestricted
  user-supplied Lua. Reuse and adapt the existing scripts where appropriate.
- Sanitize values on the DCS side and filter known selections when reliable,
  to avoid sending functions, cycles, and unnecessary data over the connection.
- Normalize Lua tables and DCS data shapes in .NET, then project to the
  requested output format. Account for sparse or mixed tables, empty tables,
  invalid values, and serialization errors.
- Keep BriefingRoom-specific transformations out of the DCS hook. Do not
  compile Lua or move the entire projection pipeline into DCS without
  measuring transfer size and simulator responsiveness first.
- Show progress and clear failure messages. Investigate batching or
  frame-friendly scheduling if measurements show long-running queries.

### 4. Export, review and move

- Summarize the selected data, duplicate IDs, unknown mod ownership, missing
  fields, and failed or incomplete extraction steps.
- Write the complete selected extraction to a new timestamped staging folder,
  then publish that folder only after all files have been written. Never
  overwrite prior exports or write directly into the BriefingRoom installation.
- Group extracted units into module folders for both vanilla DCS content and
  mods. For BR JSON, place each category's unit file and matching BRInfo file
  together in its module folder. Group units without a module ID as Base game,
  matching BriefingRoom's convention, without fabricating a module ID. Report
  uncertain ownership for review and detect unsafe or conflicting folder names.
- Let users open and review the completed export folder, then move it into
  BriefingRoom when ready. Each export contains only the selected scope; before
  replacing existing files, contributors must merge unrelated units and
  curated BRInfo they intend to keep.
- Offer raw JSON snapshots for advanced use and optional MongoDB output for
  existing database workflows. The basic JSON path must not require MongoDB,
  Docker, Node.js, or internet access.

## Data ownership and compatibility

- **DCS-derived unit data:** refresh from extraction, limited to the selected
  scope.
- **BriefingRoom BRInfo:** BRInfo is authoritative for unit families, flags,
  operators, and operational date ranges. Standalone exports do not import or
  merge existing BRInfo. Use exact type matches from the legacy
  `UnitOperators.json` and `UnitOperatorsMods.json` catalogs for available
  operators. Do not guess missing operators or dates. Generate BRInfo
  placeholders with empty families and default flags; include an empty
  `operators` map when no curated mapping exists and flag it for review.
  Serialize `operators` last. When manually merging an export into BR, preserve
  any existing curated values. Complete placeholders before relying on units
  in missions.
- **Weapon dates and templates:** treat these as separate curated data and
  review them independently from unit operators.
- **Mod metadata:** preserve or propose the BR mod definition and module
  mapping; a raw unit export alone is not necessarily a complete mod
  contribution.
- **Legacy compatibility:** retain the current miner until equivalent
  functionality has been verified, including the separate DWE projections.
  Existing DWE views still depend on `UnitOperators`; BR unit views no longer
  do.
- **MongoDB:** preserve relevant collection, key, and upsert behavior when
  implementing this optional output. Review duplicate keys and partial runs
  explicitly; do not silently overwrite or delete data.

BriefingRoom reads operators from BRInfo first and falls back to legacy unit
JSON when BRInfo has no operator map. An empty map is distinct from an omitted
map in the current loader; verify the loader's behavior before using a
placeholder in missions. The extractor never writes operators into unit JSON.
It embeds the curated legacy operator catalogs for matching during BR export.

## Architecture and integration

```text
Data miner repository
  Shared extraction engine
    DCS connection + Lua queries
    Normalization + diagnostics
    BR JSON / raw JSON / optional MongoDB writers
  Shared guided setup and user interface
    BriefingRoom-focused workflow
    Advanced miner workflow

BriefingRoom repository
  Potential future integration of the shared engine and guided workflow
```

- Keep the extraction engine independent of the UI and storage writer so the
  same logic can support both workflows.
- Build and validate the standalone miner first. Decide later whether BR
  consumes shared source through a pinned Git submodule, a packaged executable,
  or another approach. Do not require end users to initialise a submodule.
- Bundle required components for the end user where licensing and dependency
  policies permit. A MongoDB .NET driver or other new dependency requires
  explicit approval.
- Design the normal workflow to run locally without telemetry or a remote
  service. MongoDB, when selected, is optional and its connection must be
  explicit.
- The current hooks accept Lua over a loopback RPC endpoint. Investigate a
  more restricted interface and safe hook lifecycle; do not treat loopback
  alone as protection from other local processes.

## Phased delivery

1. **Connection proof — partial:** GUI and mission checks, setup diagnostics,
   hook repair, version/profile checks, and payload initialization exist.
   Verify Pelican compatibility, licensing, installation lifecycle, and
   permissions before claiming end-user-ready setup.
2. **Unit extraction engine — implemented:** all four unit categories,
   sanitization, normalization, BR projection, and raw snapshots are covered
   by focused checks; live extraction was verified on representative data and
   a 220-unit run.
3. **Guided unit workflow — implemented:** module/category selection,
   select-all/clear actions, optional manual scan, automatic scan on export,
   progress, and error reporting are in place. The latest workflow has been
   exercised successfully in the desktop app.
4. **BriefingRoom unit output — implemented and verified:** separate
   timestamped package, Core/Mods/BaseGame folders, BRInfo placeholders,
   curated operator matching, Open export folder, loader compatibility, and
   manual move into BR have been confirmed working.
5. **Expand coverage — pending:** maps, templates, and other non-unit data
   are not implemented.
6. **Advanced outputs — partial:** raw JSON is implemented. DWE parity and
   optional MongoDB output remain future work.
7. **BR integration — pending:** choose a packaging/sharing approach after
   the standalone workflow and loader compatibility are verified.

## Acceptance checks

- A non-technical user can set up communication, select one mod, understand
  issues, and export BR-compatible data without a database.
- Each run publishes a separate complete export folder and never overwrites a
  prior export. Contributors are warned that the selected scope is not merged
  with unrelated BR data.
- Extracted vanilla and mod units are grouped by module, with matching BRInfo
  beside each BR JSON unit file; units without a module ID are grouped as Base
  game and uncertain ownership is reported for review.
- Curated operators are emitted in BRInfo and never in unit JSON. Existing
  BRInfo is not overwritten by the exporter; contributors preserve curated
  data when manually merging. Unknown operators and dates are clearly reported
  rather than fabricated.
- The guided workflow requires both GUI and mission connections before moving
  to selection. Keep the underlying engine independent of the UI so GUI-only
  extraction can remain possible in a future integration.
- Failed or incomplete runs cannot publish a final export folder.
- Continue comparing normal and modded results against current miner output,
  especially for newly supported data and large results.
- The current desktop export flow and BriefingRoom move/loader check were
  confirmed working by the user.

## Existing reference points

- [Current miner setup and BR export notes](README.md)
- [DCS extraction scripts](legacy/tables/)
- [Current MongoDB projections](legacy/views/)
- [Pelican hooks](pelicanHooks/)
- [Curated data sets used by legacy and DWE workflows](legacy/customDataSets/)

## Open decisions

- Which Pelican version and installation method can be safely bundled?
- How should reliable mod ownership be determined when DCS exposes ambiguous
  source paths or module identifiers?
- What should a raw snapshot preserve, and how should its schema be versioned?
- Which DWE and MongoDB workflows need strict compatibility in the first
  release?
- How should the shared engine and UI be packaged for BR?
