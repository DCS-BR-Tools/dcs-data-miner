# Data Miner
Project initially created as part of: https://github.com/JonathanTurnock/dcs-mission-maker

The legacy JavaScript miner in `legacy` uses MongoDB and DCS to mine data.

## Windows extractor

The first stage of the replacement extractor is a Windows .NET 10 Blazor desktop
app using Microsoft Edge WebView2 Runtime.
It checks Pelican's GUI endpoint and Lua RPC, reports the DCS version, and
checks the mission endpoint separately. The guided workflow requires both
connections and a running mission before advancing. The selection page can
scan and review mod and DCS unit metadata, then extract selected units to
BriefingRoom JSON or raw JSON. Selections are not saved between sessions.

Run it from the repository root with the .NET 10 SDK:

```powershell
dotnet run --project Extractor\Extractor.csproj
```

If the GUI connection fails, select the active DCS Saved Games profile and
installation folder and choose **Inspect setup**. If the GUI connects, setup
options are hidden but remain available under **Manage setup**. When both
connections succeed, the app advances to the selection preview. The app checks
the Pelican DLL, the two
miner hooks, and the installation's `Scripts\MissionScripting.lua`. It cannot
identify which profile owns an already-running endpoint. It offers to install
or repair the bundled hooks and add a guarded mission loader before DCS
sanitization; review the listed paths and explicitly confirm. Existing files
are backed up alongside their originals. Restart DCS after repair, start a
mission for the mission endpoint, and check again. A DCS update may replace the
mission scripting file. Some installation folders require administrator
permissions. Expand **See more: diagnostic details** for connection errors and
the paths checked during setup.

The app suggests the profile reported by a connected GUI endpoint and finds
installations from a single running DCS process, standard Eagle Dynamics and
Steam library locations. It also lists profiles in the Windows Saved Games
folder. When detection is ambiguous or incomplete, select or browse manually.
Always verify both paths before making changes; the app cannot reliably pair
multiple running DCS instances. **Detect locations** refreshes suggestions
without replacing entered paths.

The UI uses local snapshots of BriefingRoom's CSS and Bootstrap 5
styles, so it works offline. These snapshots are not automatically synchronized
with future BriefingRoom style changes.

On the selection page, **Scan for mods** queries loaded DCS unit metadata; it
does not scan mod folders. Select module candidates and available unit types,
then scan them for a read-only review of unit IDs and names. The scanner uses
the source paths reported by DCS, not a maintained module list. Content with
installation-relative `Mods` or `CoreMods` paths appears under **DCS modules**,
collapsed by default below **Mods**; mods installed inside DCS also appear
there. Select **Base game** within that section to review units without a
module ID. Paths under the active Saved Games profile appear under **Mods**,
and missing or unrecognized paths are marked for review. Paths alone do not
prove official or third-party ownership. Unloaded or non-unit mods may not
appear. Failed scans discard partial results.
Use **Select all mods**, **Select all DCS modules**, and **Select all
available** unit categories to include every displayed option in a scan;
**Clear** buttons are provided for each group. Every unit listed in the scan
review is included in the export.

After choosing modules and categories, scanning units for review is optional.
Choose a format and an existing parent folder, then choose
**Extract and export selected units**; if there is no current scan, the app
scans the selections automatically first. Every successful run, for either output
format, is written to a new timestamped `DCSDataMinerExport-*` folder beneath
that parent. The app writes to a staging folder and publishes the completed
export only after all files have been written. It never writes to the
BriefingRoom installation; use **Open export folder** to inspect the package,
then move it there when ready.
Module folders are created under `Core\<module>` or `Mods\<module>`; units
without a module ID use `Core\BaseGame`. Installation-path classification
does not prove ownership. Invalid filename characters are replaced with
underscores; conflicting module folders are rejected rather than merged.

BriefingRoom exports contain category files such as `UnitPlanes.json` and
matching `UnitPlanesBRInfo.json`. New BRInfo entries have empty families and
default flags; complete them before using these units in missions. Unknown
operators and dates are not guessed. Existing curated operator catalogs are
matched by exact unit type (`UnitOperators.json` for Core and
`UnitOperatorsMods.json` for Mods) and written to BRInfo; operator fields are
not written to unit JSON. Units without a matching catalog entry are flagged
for operator review and receive an empty `operators` map. Each export contains the selected
extraction, not a merge with existing BriefingRoom files. Before replacing
files in an existing module folder, merge any unrelated units and curated
BRInfo entries you want to keep. Check compatibility with the current
BriefingRoom folder layout before moving files.

Raw files use names such as `UnitPlanes.raw.json`. Their root contains
`schemaVersion` (currently `1`), `module` (empty for base game), `category`,
and `units`. Each unit has `type`, `dcsVersion`, `sourcePath`,
`uncertainSource`, `data` (sanitized DCS data), `derived` (additional extracted
metadata), and `sanitization` counts. Raw files can contain local paths; review
them before sharing.

The app publishes each format as a separate folder. It does not overwrite
previous exports or create backups. A failed write does not publish a final
export folder; temporary staging output is removed.

Install a compatible [Pelican](https://dcs-dropzone.app/#/pelican) DLL
separately at `Saved Games\<profile>\Mods\tech\Pelican\bin\pelican.dll`;
the app checks its presence, not its version or compatibility. It does not
download Pelican or automatically change an unrecognized mission script or
resolve port conflicts. For manual recovery, restore the adjacent
`.data-miner-backup-*` files, or remove the newly installed hooks and the
marked data-miner loader block, then restart DCS.

To uninstall the miner hooks, select the Saved Games profile and choose
**Uninstall miner hooks**. After confirmation, matching hooks are backed up and
removed; modified hooks are kept for manual review. Pelican and
`MissionScripting.lua` are not changed by default. Optionally select the DCS
installation and check **Also remove the miner loader** to back up the file and
remove the recognized loader while preserving other edits. That loader is
shared by all profiles using the installation. If it is left in place, it can
load a mission hook if one is present in the selected or another profile.
Other loaders may fail if the mission hook is removed. Restart DCS to stop
hooks that are already running.

**Security:** the existing miner hooks listen on localhost without
authentication and allow other local processes to execute Lua inside DCS.
Only install them on a trusted computer. Closing the extractor does not stop
the hooks; remove them and restart DCS when they are no longer needed.

Run the focused extractor checks with:

```powershell
dotnet run --project Extractor.Tests\Extractor.Tests.csproj
```

## Legacy JavaScript miner

The legacy miner requires the [Pelican RPC communication mod](https://dcs-dropzone.app/#/pelican).
Run the following legacy commands from the `legacy` folder:

```powershell
Set-Location .\legacy
```

The MongoDB connection string belongs in the local, gitignored `config.js`.
Create it from the credential-free example, then replace the placeholder
`MONGO_URL` with your connection string:

```powershell
if (-not (Test-Path .\config.js)) {
    Copy-Item .\config.example.js .\config.js
}
```

Do not commit `config.js`. The legacy scripts load it by its existing filename.

NOTE: Some exporters also require a mission to be running (i.e. Terrain), these will fail and notify 
in the console but be aware any conections to the `MISSION` environment WILL fail unless a mission is running.

## _id, @created and @dcsversion

> As exports occur the exported object is hashed, this is the document ID.
> As it gets added to the DB it has a `@created` field.
> 
> Repeat runs will not create duplicate documents, but note if something changes in the data the ID will different 
> and the document will be populated with a newer `@created` field.
> 
> Each object also has an `@dcsversion` field which denotes what DCS version was used for exporting.

## Usage

### MongoDB

MongoDB is a document store, it allows you to `filter` data and also `project` results.

Filtering is the act of writing a query to get a subset of results.

![img.png](img.png)

Projecting is the act of specifying how much of the matched document you want returned.

![img_1.png](img_1.png)

MongoDB also supports Mapping from one table to another to join data.

> TBC IMG

#### Starting

To run MongoDB you will need Docker Installed along with docker-compose.

From the `legacy` folder, run:

```shell
docker-compose up -d
```

#### Connecting

Install MongoDB Compass and ensure the connection succeeds

By Default the connection string is `mongodb://admin:admin@localhost:27017/`

> https://www.mongodb.com/products/compass

### Seed

To seed the MongoDB from your active DCS instance DCS must be running.

The script will validate the connection to DCS before starting.

Run the script from the `legacy` folder:

```shell
node seed.js 
```

extra options can be found by using
```shell
node seed.js --help
```

if you need to create views then use
```shell
node seed.js --only=views
```

Once run the MongoDB will have a new database and tables.

### BriefingRoom unit exports

The BR aircraft, helicopter, vehicle, and ship views no longer join or export
operator data. BriefingRoom maintains operators and their operational dates in
the matching `*BRInfo.json` files; preserve those files when updating extracted
unit data. The separate DWE views still use the `UnitOperators` collection.

After updating the miner, run `node seed.js --only=views` to update existing
MongoDB views before exporting. Use a BriefingRoom version that reads operators
from BRInfo with these exports.