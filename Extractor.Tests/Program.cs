using System.Net;
using System.Text;
using System.Text.Json;
using Extractor;

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

var root = Path.Combine(Path.GetTempPath(), "dcs-data-miner-test-" + Guid.NewGuid().ToString("N"));
var profile = Path.Combine(root, "profile");
var installation = Path.Combine(root, "installation");
var hooks = Path.Combine(root, "hooks");
var script = Path.Combine(installation, "Scripts", "MissionScripting.lua");
var gui = Path.Combine(profile, "Scripts", "Hooks", "PelicanDataMinerGameGUI.lua");
var mission = Path.Combine(profile, "Scripts", "PelicanDataMinerMission.lua");
var dll = Path.Combine(profile, "Mods", "tech", "Pelican", "bin", "pelican.dll");
const string initialScript = "dofile('Scripts/ScriptingSystem.lua')\r\n--Sanitize Mission Scripting environment\r\nsanitizeModule('lfs')\r\n";

try
{
    var workflow = new ConnectionWorkflow();
    Assert(!workflow.ShowSetup && !workflow.SelectionPage, "Setup must stay hidden while the initial connection is checked.");
    workflow.CompleteCheck(false, true);
    Assert(workflow.ShowSetup && !workflow.CanContinue && !workflow.SelectionPage, "A failed GUI check must show setup, even when mission succeeds.");
    workflow.CompleteCheck(true, false);
    Assert(!workflow.ShowSetup && !workflow.CanContinue && !workflow.SelectionPage, "A missing mission must block selection without automatically showing setup.");
    workflow.ToggleSetup();
    Assert(workflow.ShowSetup, "Setup must remain accessible after a successful GUI check.");
    workflow.CompleteCheck(true, true);
    Assert(workflow.SelectionPage && workflow.CanContinue && !workflow.ShowSetup, "Both connections must advance to selection.");
    workflow.ShowConnection();
    Assert(!workflow.SelectionPage && workflow.CanContinue, "Returning to the connection page must retain the successful check.");
    workflow.Continue();
    Assert(workflow.SelectionPage, "A successful check must allow returning to selection.");
    workflow.BeginCheck();
    Assert(!workflow.CanContinue && !workflow.SelectionPage && !workflow.ShowSetup, "Rechecking must invalidate previous success.");
    workflow.Continue();
    Assert(!workflow.SelectionPage, "Selection must not open while a connection check is pending.");

    Directory.CreateDirectory(profile);
    Directory.CreateDirectory(Path.GetDirectoryName(script)!);
    Directory.CreateDirectory(hooks);
    File.WriteAllText(script, initialScript);
    File.WriteAllText(Path.Combine(hooks, "PelicanDataMinerGameGUI.lua"), "gui");
    File.WriteAllText(Path.Combine(hooks, "PelicanDataMinerMission.lua"), "mission");
    var missingPelican = Setup.Inspect(profile, installation, hooks);
    Assert(missingPelican.Changes.Count == 0, "Missing Pelican must prevent repairs.");
    Assert(missingPelican.Checks.Count == 4 && missingPelican.Checks.All(c => c.NeedsAttention), "Missing dependencies must be visible in the check summaries.");

    Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
    File.WriteAllText(dll, "dummy");
    Directory.CreateDirectory(Path.GetDirectoryName(gui)!);
    File.WriteAllText(gui, "custom hook");
    var report = Setup.Inspect(profile, installation, hooks);
    Assert(report.Changes.Count == 3, "Expected two hook repairs and a mission loader.");
    Assert(report.Checks.Single(c => c.Name == "Pelican").NeedsAttention == false &&
        report.Checks.Count(c => c.NeedsAttention) == 3, "Check summaries must distinguish installed Pelican from repairs.");
    Setup.Apply(report.Changes);
    Assert(File.ReadAllText(gui) == "gui" && File.ReadAllText(mission) == "mission", "Hooks were not installed.");
    Assert(Directory.GetFiles(Path.GetDirectoryName(gui)!, Path.GetFileName(gui) + ".data-miner-backup-*").Any(p => File.ReadAllText(p) == "custom hook"), "Hook backup missing.");
    Assert(Directory.GetFiles(Path.GetDirectoryName(script)!, Path.GetFileName(script) + ".data-miner-backup-*").Any(p => File.ReadAllText(p) == initialScript), "Mission script backup missing.");
    var updated = File.ReadAllText(script);
    Assert(updated.IndexOf("PelicanDataMinerMission.lua", StringComparison.Ordinal) < updated.IndexOf("--Sanitize", StringComparison.Ordinal), "Loader must precede sanitization.");
    var repaired = Setup.Inspect(profile, installation, hooks);
    Assert(repaired.Changes.Count == 0, "Repair must be idempotent.");
    Assert(repaired.Checks.Count == 4 && repaired.Checks.All(c => !c.NeedsAttention), "A recognized setup must report each successful check.");
    Assert(Setup.Inspect(profile, "", hooks).Checks.Single(c => c.Name == "Mission scripting").NeedsAttention, "Missing installation must not appear successful.");

    var unrelated = Path.Combine(Path.GetDirectoryName(gui)!, "Unrelated.lua");
    File.WriteAllText(unrelated, "unrelated");
    var uninstall = Setup.InspectUninstall(profile, hooks);
    Assert(uninstall.Changes.Count == 2 && uninstall.Changes.All(c => c.Updated == null), "Uninstall must only remove recognized hooks.");
    Setup.Apply(uninstall.Changes);
    Assert(!File.Exists(gui) && !File.Exists(mission), "Recognized hooks must be removed.");
    Assert(File.ReadAllText(script) == updated && File.Exists(dll) && File.ReadAllText(unrelated) == "unrelated", "Uninstall must preserve the mission script, Pelican and unrelated hooks.");
    Assert(Directory.GetFiles(Path.GetDirectoryName(mission)!, Path.GetFileName(mission) + ".data-miner-backup-*").Any(p => File.ReadAllText(p) == "mission"), "Removed hook backup missing.");
    Assert(Setup.InspectUninstall(profile, hooks).Changes.Count == 0, "Uninstall must be idempotent.");

    Setup.Apply(Setup.Inspect(profile, installation, hooks).Changes);
    File.WriteAllText(gui, "customized");
    uninstall = Setup.InspectUninstall(profile, hooks);
    Assert(uninstall.Changes.Count == 1 && uninstall.Changes[0].Path == mission &&
        uninstall.Messages.Any(m => m.Contains("will be kept")), "Modified hooks must be retained and reported.");
    File.WriteAllText(mission, "changed after inspection");
    try { Setup.Apply(uninstall.Changes); throw new Exception("Stale uninstall was not rejected."); }
    catch (IOException) { }
    Assert(File.ReadAllText(mission) == "changed after inspection" && File.ReadAllText(gui) == "customized", "Stale uninstall must preserve files.");
    File.WriteAllText(mission, "mission");
    File.Delete(Path.Combine(hooks, "PelicanDataMinerMission.lua"));
    Assert(!Setup.InspectUninstall(profile, hooks).Changes.Any(c => c.Path == mission), "Uninstall must not delete hooks without the bundled copy.");
    File.WriteAllText(Path.Combine(hooks, "PelicanDataMinerMission.lua"), "mission");

    Assert(Setup.InspectUninstall(profile, hooks, "", true).Changes.Count == 0, "Loader removal requires the installation path.");
    var appended = "\r\n-- User changes\r\n";
    var scriptWithBom = Encoding.UTF8.Preamble.ToArray().Concat(Encoding.UTF8.GetBytes(updated + appended)).ToArray();
    File.WriteAllBytes(script, scriptWithBom);
    uninstall = Setup.InspectUninstall(profile, hooks, installation, true);
    Assert(uninstall.Changes.Any(c => c.Path == script), "Optional uninstall must include the recognized loader.");
    File.AppendAllText(script, "-- Changed after inspection");
    try { Setup.Apply(uninstall.Changes); throw new Exception("Stale script uninstall was not rejected."); }
    catch (IOException) { }
    Assert(File.Exists(mission), "Stale script must prevent deleting hooks.");
    File.WriteAllBytes(script, scriptWithBom);
    Setup.Apply(Setup.InspectUninstall(profile, hooks, installation, true).Changes);
    var expectedScript = Encoding.UTF8.Preamble.ToArray().Concat(Encoding.UTF8.GetBytes(initialScript + appended)).ToArray();
    Assert(File.ReadAllBytes(script).SequenceEqual(expectedScript), "Removing the loader must preserve the BOM and other changes.");
    Assert(Directory.GetFiles(Path.GetDirectoryName(script)!, Path.GetFileName(script) + ".data-miner-backup-*").Any(p => File.ReadAllBytes(p).SequenceEqual(scriptWithBom)), "Uninstalled mission script backup missing.");
    Assert(File.ReadAllText(gui) == "customized" && File.Exists(dll), "Optional removal must preserve modified hooks and Pelican.");
    File.WriteAllText(mission, "mission");
    File.WriteAllText(script, updated.Replace("-- END DCS DATA MINER", "-- END DCS DATA MINER modified"));
    Assert(Setup.InspectUninstall(profile, hooks, installation, true).Changes.Count == 0, "Modified loader must block uninstall rather than overwrite changes.");

    File.WriteAllText(gui, "changed");
    report = Setup.Inspect(profile, installation, hooks);
    File.WriteAllText(gui, "changed again");
    try { Setup.Apply(report.Changes); throw new Exception("Stale repair was not rejected."); }
    catch (IOException) { }
    Assert(File.ReadAllText(gui) == "changed again", "Stale repair overwrote a file.");

    File.WriteAllText(script, initialScript.Replace("--Sanitize Mission Scripting environment", "-- different marker"));
    Assert(!Setup.Inspect(profile, installation, hooks).Changes.Any(c => c.Path == script), "Unrecognized scripting file must not be edited.");
    File.WriteAllText(script, "dofile('Scripts/ScriptingSystem.lua')\n--Sanitize Mission Scripting environment\ndofile('PelicanTestMission.lua')\n");
    Assert(!Setup.Inspect(profile, installation, hooks).Changes.Any(c => c.Path == script), "Existing Pelican mission loader must not be duplicated.");
    File.WriteAllText(script, updated + "\ndofile('PelicanTestMission.lua')\n");
    Assert(Setup.Inspect(profile, installation, hooks).Messages.Any(m => m.Contains("inspect it manually")), "Additional Pelican mission loaders must be reported.");
    File.WriteAllBytes(script, Encoding.UTF8.Preamble.ToArray().Concat(Encoding.UTF8.GetBytes(initialScript)).ToArray());
    var bomRepair = Setup.Inspect(profile, installation, hooks).Changes.Single(c => c.Path == script);
    Assert(bomRepair.Updated.AsSpan().StartsWith(Encoding.UTF8.Preamble), "Mission script UTF-8 BOM must be preserved.");
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(gui)!, "Other.lua"), "port = 1234");
    var conflict = Setup.Inspect(profile, installation, hooks);
    Assert(!conflict.Changes.Any(c => c.Path == gui), "Conflicting GUI port must not be installed.");
    Assert(conflict.Checks.Single(c => c.Name == "GUI hook").NeedsAttention, "Port conflicts must be visible in check summaries.");

    var uri = new Uri("http://127.0.0.1:1234/");
    var health = """{"name":"pelican","status":"OK","version":"0.0.4"}""";
    using var good = new HttpClient(new FakeHandler(health, """{"jsonrpc":"2.0","id":"1","result":"2.9.0"}"""));
    Assert((await Connection.CheckAsync(good, uri, true)).Connected, "Valid GUI RPC should connect.");
    using var missionGood = new HttpClient(new FakeHandler(health, """{"jsonrpc":"2.0","id":"1","result":"data-miner-connection-ok"}"""));
    Assert((await Connection.CheckAsync(missionGood, uri, false)).Connected, "Valid mission RPC should connect.");
    using var rpcError = new HttpClient(new FakeHandler(health, """{"jsonrpc":"2.0","id":"1","error":{"message":"failed"}}"""));
    Assert(!(await Connection.CheckAsync(rpcError, uri, true)).Connected, "RPC error must fail.");
    using var wrongResult = new HttpClient(new FakeHandler(health, """{"jsonrpc":"2.0","id":"1","result":"wrong"}"""));
    Assert(!(await Connection.CheckAsync(wrongResult, uri, false)).Connected, "Wrong mission result must fail.");
    using var wrongHealth = new HttpClient(new FakeHandler("[]"));
    Assert(!(await Connection.CheckAsync(wrongHealth, uri, true)).Connected, "Unexpected health response must fail.");

    var savedGames = Path.Combine(root, "Saved Games");
    var discoveredProfile = Path.Combine(savedGames, "DCS.custom");
    var installRoot = Path.Combine(root, "Eagle Dynamics");
    var detectedInstallation = Path.Combine(installRoot, "DCS World");
    var incompleteInstallation = Path.Combine(installRoot, "DCS incomplete");
    Directory.CreateDirectory(discoveredProfile);
    Directory.CreateDirectory(Path.Combine(detectedInstallation, "bin"));
    Directory.CreateDirectory(Path.Combine(detectedInstallation, "Scripts"));
    Directory.CreateDirectory(Path.Combine(incompleteInstallation, "bin"));
    File.WriteAllText(Path.Combine(detectedInstallation, "bin", "DCS.exe"), "");
    File.WriteAllText(Path.Combine(detectedInstallation, "Scripts", "MissionScripting.lua"), "");
    File.WriteAllText(Path.Combine(incompleteInstallation, "bin", "DCS.exe"), "");
    var found = Discovery.FindCandidates(savedGames, [installRoot], [detectedInstallation], 1);
    Assert(found.Profiles.SequenceEqual([discoveredProfile]), "Saved Games profiles must be discovered.");
    Assert(found.Installations.SequenceEqual([detectedInstallation]) && found.RunningInstallations.SequenceEqual([detectedInstallation]), "Installation discovery must validate and deduplicate candidates.");
    var ambiguous = Discovery.FindCandidates(savedGames, [installRoot], [detectedInstallation], 2);
    Assert(ambiguous.RunningInstallations.Count == 0 && ambiguous.Messages.Any(m => m.Contains("Multiple DCS")), "Multiple running processes must not be presented as one active installation.");
    var inaccessible = Discovery.FindCandidates(savedGames, [installRoot], [], 1);
    Assert(inaccessible.RunningInstallations.Count == 0 && inaccessible.Messages.Any(m => m.Contains("could not be identified")), "Unknown running installation must require selection.");

    using var profileResponse = new HttpClient(new FakeHandler(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "profile", result = discoveredProfile + Path.DirectorySeparatorChar })));
    var detectedProfile = await Connection.GetProfileAsync(profileResponse, uri);
    Assert(detectedProfile.Connected && detectedProfile.Message == discoveredProfile, "Active profile must come from the GUI RPC.");
    using var invalidProfile = new HttpClient(new FakeHandler("""{"jsonrpc":"2.0","id":"profile","result":"relative-path"}"""));
    Assert(!(await Connection.GetProfileAsync(invalidProfile, uri)).Connected, "Relative or inaccessible profile paths must be rejected.");
    using var invalidProfileId = new HttpClient(new FakeHandler(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "wrong", result = discoveredProfile })));
    Assert(!(await Connection.GetProfileAsync(invalidProfileId, uri)).Connected, "A profile response with the wrong RPC id must be rejected.");

    var rpc = new Uri("http://127.0.0.1:1234/rpc?env=default");
    const string dcsProfile = "C:/Saved Games/DCS";
    const string discoveryResponse = """{"jsonrpc":"2.0","id":"miner-scan","result":{"profile":"C:/Saved Games/DCS/","modules":{"WWII Armour and Technics":{"categories":{"vehicles":{"paths":{"./Mods/tech/WWII Units/Database/file.lua":true},"missing":false}}},"Mod X":{"categories":{"planes":{"paths":{"C:/Saved Games/DCS/Mods/aircraft/X/db.lua":true},"missing":false},"ships":{"paths":{"./CoreMods/ships/X.lua":true,"C:/Saved Games/DCS/Mods/tech/X/db.lua":true},"missing":false}}},"Unknown":{"categories":{"vehicles":{"paths":[],"missing":true}}}},"missingOrigin":3,"unassignedCategories":{"planes":true,"ships":true}}}""";
    using var modClient = new HttpClient(new FakeHandler(discoveryResponse));
    var discovered = await ModScanner.DiscoverAsync(modClient, rpc);
    var official = discovered.Mods.Single(m => m.Id == "WWII Armour and Technics");
    var mod = discovered.Mods.Single(m => m.Id == "Mod X");
    var unknown = discovered.Mods.Single(m => m.Id == "Unknown");
    Assert(official.Categories.Count == 0 && official.InstallationCategories.SetEquals(["vehicles"]) &&
        mod.Categories.SetEquals(["planes", "ships"]) && mod.InstallationCategories.SetEquals(["ships"]) &&
        !mod.HasUncertainSources && unknown.HasUncertainSources && unknown.Categories.SetEquals(["vehicles"]) &&
        discovered.MissingOriginCount == 3 && discovered.UnassignedCategories.SetEquals(["planes", "ships"]),
        "Discovery must classify sources per category, preserving mixed and unknown origins.");
    Assert(ModScanner.ClassifySource(@".\Mods\tech\WWII Units\db.lua", dcsProfile) == ModScanner.SourceKind.Installation &&
        ModScanner.ClassifySource(@"COREMODS\aircraft\X.lua", dcsProfile) == ModScanner.SourceKind.Installation &&
        ModScanner.ClassifySource(@"c:\saved games\dcs\Mods\X.lua", dcsProfile) == ModScanner.SourceKind.Profile &&
        ModScanner.ClassifySource(@"C:\Saved Games\DCS-other\Mods\X.lua", dcsProfile) == ModScanner.SourceKind.Unknown &&
        ModScanner.ClassifySource(@"D:\DCS\Mods\X.lua", dcsProfile) == ModScanner.SourceKind.Unknown &&
        ModScanner.ClassifySource(@"./Mods/../other.lua", dcsProfile) == ModScanner.SourceKind.Unknown &&
        ModScanner.ClassifySource("", dcsProfile) == ModScanner.SourceKind.Unknown,
        "Source classification must respect profile boundaries and preserve ambiguous paths.");
    using var emptyModClient = new HttpClient(new FakeHandler("""{"jsonrpc":"2.0","id":"miner-scan","result":{"profile":"C:/Saved Games/DCS","modules":[],"missingOrigin":0,"unassignedCategories":[]}}"""));
    var emptyDiscovery = await ModScanner.DiscoverAsync(emptyModClient, rpc);
    Assert(emptyDiscovery.Mods.Count == 0 && emptyDiscovery.UnassignedCategories.Count == 0,
        "Empty Lua tables must produce empty module and unassigned lists.");
    using var invalidUnassigned = new HttpClient(new FakeHandler("""{"jsonrpc":"2.0","id":"miner-scan","result":{"profile":"C:/Saved Games/DCS","modules":[],"missingOrigin":1,"unassignedCategories":[]}}"""));
    try { await ModScanner.DiscoverAsync(invalidUnassigned, rpc); throw new Exception("Inconsistent unassigned categories must fail."); }
    catch (InvalidDataException) { }
    using var luaErrorClient = new HttpClient(new FakeHandler("""{"jsonrpc":"2.0","id":"miner-scan","result":{"error":{"message":"Failed","data":"test error"}}}"""));
    try { await ModScanner.DiscoverAsync(luaErrorClient, rpc); throw new Exception("Lua errors must not appear successful."); }
    catch (InvalidDataException ex) { Assert(ex.Message.Contains("test error"), "Lua errors must retain diagnostics."); }
    using var invalidDiscovery = new HttpClient(new FakeHandler("""{"jsonrpc":"2.0","id":"miner-scan","result":{"profile":"C:/Saved Games/DCS","modules":[],"missingOrigin":"bad"}}"""));
    try { await ModScanner.DiscoverAsync(invalidDiscovery, rpc); throw new Exception("Invalid discovery must fail."); }
    catch (InvalidDataException) { }
    using var unitsClient = new HttpClient(new FakeHandler(
        """{"jsonrpc":"2.0","id":"miner-scan","result":{"units":[{"module":"Mod X","type":"X-1","displayName":"Example","path":"C:/Saved Games/DCS/Mods/X.lua"},{"module":"Mod X","type":"","displayName":"","path":""}]}}""",
        """{"jsonrpc":"2.0","id":"miner-scan","result":{"units":[{"module":"Mod X","type":"Core","displayName":"Core","path":"./Mods/tech/X.lua"},{"module":"Mod X","type":"Unknown","displayName":"Unknown","path":""}]}}"""));
    var scan = await ModScanner.ScanAsync(unitsClient, rpc, ["Mod X"], [], ["planes", "ships"], dcsProfile);
    Assert(scan.Units.Count == 2 && scan.Units[0].Type == "X-1" && scan.Units[0].Category == "planes" &&
        !scan.Units[0].UncertainSource && scan.Units[1].UncertainSource &&
        scan.MissingTypeCount == 1 && scan.ExcludedInstallationCount == 1,
        "Scan must retain selected and uncertain results while reporting missing types and excluded installation content.");
    using var installationClient = new HttpClient(new FakeHandler(
        """{"jsonrpc":"2.0","id":"miner-scan","result":{"units":[{"module":"Mod X","type":"Core","displayName":"Core","path":"./Mods/tech/X.lua"}]}}"""));
    var installationScan = await ModScanner.ScanAsync(installationClient, rpc, [], ["Mod X"], ["ships"], dcsProfile);
    Assert(installationScan.Units.Count == 1 && installationScan.ExcludedInstallationCount == 0,
        "Installation content must be available when its module is selected.");
    const string mixedResponse = """{"jsonrpc":"2.0","id":"miner-scan","result":{"units":[{"module":"Shared","type":"Profile","displayName":"Profile","path":"C:/Saved Games/DCS/Mods/Shared.lua"},{"module":"Shared","type":"Installation","displayName":"Installation","path":"./Mods/tech/Shared.lua"},{"module":"Other","type":"Other installation","displayName":"Other installation","path":"./CoreMods/Other.lua"}]}}""";
    using var mixedClient = new HttpClient(new FakeHandler(mixedResponse, mixedResponse, mixedResponse));
    var mixedMods = await ModScanner.ScanAsync(mixedClient, rpc, ["Shared"], ["Other"], ["ships"], dcsProfile);
    Assert(mixedMods.Units.Select(u => u.Type).SequenceEqual(["Other installation", "Profile"]) &&
        mixedMods.ExcludedInstallationCount == 1,
        "Selecting a different DCS module must not include installation content from a mod with a shared origin.");
    var mixedInstallation = await ModScanner.ScanAsync(mixedClient, rpc, ["Other"], ["Shared"], ["ships"], dcsProfile);
    Assert(mixedInstallation.Units.Select(u => u.Type).SequenceEqual(["Installation"]) &&
        mixedInstallation.ExcludedOtherSourcesCount == 1 && mixedInstallation.ExcludedInstallationCount == 1,
        "Selecting DCS content must not include mod content sharing its origin.");
    var mixedBoth = await ModScanner.ScanAsync(mixedClient, rpc, ["Shared"], ["Shared", "Other"], ["ships"], dcsProfile);
    Assert(mixedBoth.Units.Count == 3 && mixedBoth.ExcludedInstallationCount == 0 && mixedBoth.ExcludedOtherSourcesCount == 0,
        "Selecting both sections must include both sources.");
    const string unassignedResponse = """{"jsonrpc":"2.0","id":"miner-scan","result":{"units":[{"module":"","type":"Core unit","displayName":"Core unit","path":"./CoreMods/X.lua"},{"module":"","type":"Unknown unit","displayName":"Unknown unit","path":""}]}}""";
    using var unassignedClient = new HttpClient(new FakeHandler(unassignedResponse));
    var unassignedScan = await ModScanner.ScanAsync(unassignedClient, rpc, [], [], ["ships"], dcsProfile, true);
    Assert(unassignedScan.Units.Count == 2 && unassignedScan.Units.All(u => u.Module == "") &&
        unassignedScan.Units.Any(u => u.UncertainSource) && unassignedScan.ExcludedInstallationCount == 0,
        "Unassigned units must be selectable without a module and must not be excluded by source path.");
    using var unexpectedUnassigned = new HttpClient(new FakeHandler(unassignedResponse));
    try { await ModScanner.ScanAsync(unexpectedUnassigned, rpc, ["Mod X"], [], ["ships"], dcsProfile); throw new Exception("Unselected unassigned units must be rejected."); }
    catch (InvalidDataException) { }
    using var partialClient = new HttpClient(new FakeHandler(
        """{"jsonrpc":"2.0","id":"miner-scan","result":{"units":[{"module":"Mod X","type":"X-1","displayName":"Example","path":""}]}}""",
        """{"jsonrpc":"2.0","id":"miner-scan","error":{"message":"failed"}}"""));
    try { await ModScanner.ScanAsync(partialClient, rpc, ["Mod X"], [], ["planes", "ships"], dcsProfile); throw new Exception("Partial scan must fail."); }
    catch (InvalidDataException) { }
    using var wrongModuleClient = new HttpClient(new FakeHandler(
        """{"jsonrpc":"2.0","id":"miner-scan","result":{"units":[{"module":"Other","type":"X-1","displayName":"Example","path":""}]}}"""));
    try { await ModScanner.ScanAsync(wrongModuleClient, rpc, ["Mod X"], [], ["planes"], dcsProfile); throw new Exception("Unexpected module must fail."); }
    catch (InvalidDataException) { }
    const string hostileMod = "Mod\"] = true }; error('injected') --";
    var safeScript = ModScanner.BuildUnitScript("planes", [hostileMod]);
    Assert(!safeScript.Contains(hostileMod, StringComparison.Ordinal) && safeScript.Contains("\\077\\111\\100"), "Module IDs must be escaped as Lua string bytes.");

    var ship = new ScannedUnit("ships", "", "PERRY", "Perry", false, "./CoreMods/Ships/Perry.lua");
    var shipData = Element("""{"type":"PERRY","DisplayName":"Perry","Categories":{"2":"B","1":"A"},"visual":{"shape":"perry"}}""");
    var diagnostics = Element("""{"unsupported":0,"cycles":0,"invalidNumbers":0,"invalidKeys":0}""");
    Assert(OperatorCatalog.Find("PERRY", false)?["USA"]?[0]?.GetValue<int>() == 1970 &&
        OperatorCatalog.Find("UH-60L", true)?["USA"]?[1]?.GetValue<int>() == 2010 &&
        OperatorCatalog.Find("PERRY", true) == null,
        "Curated core and mod operator catalogs must be selected by source type without inventing fallback mappings.");
    var identity = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "miner-scan", result = new { profile = dcsProfile, version = "2.9" } });
    const string extractionResponse = """{"jsonrpc":"2.0","id":"miner-scan","result":{"data":{"type":"PERRY","DisplayName":"Perry","Categories":{"2":"B","1":"A"},"visual":{"shape":"perry"}},"derived":[],"sanitization":{"unsupported":0,"cycles":0,"invalidNumbers":0,"invalidKeys":0}}}""";
    using var extractionClient = new HttpClient(new FakeHandler(identity, extractionResponse, identity));
    var extracted = await UnitExtractor.ExtractAsync(extractionClient, rpc, [ship], dcsProfile);
    Assert(extracted.Units.Count == 1 && extracted.DcsVersion == "2.9", "Extraction must return the complete DCS snapshot.");
    var projected = BriefingRoomProjection.Project(extracted.Units[0]);
    Assert(projected["module"] == null && projected["categories"]!.AsArray()[0]!.GetValue<string>() == "A",
        "Base game projection must omit module IDs and normalize sparse tables.");
    using var profileChanged = new HttpClient(new FakeHandler(identity));
    try { await UnitExtractor.ExtractAsync(profileChanged, rpc, [ship], "other"); throw new Exception("Changed profile was accepted."); }
    catch (InvalidDataException) { }
    using var duplicateClient = new HttpClient(new FakeHandler());
    try { await UnitExtractor.ExtractAsync(duplicateClient, rpc, [ship, ship], dcsProfile); throw new Exception("Duplicate selection was accepted."); }
    catch (InvalidDataException) { }
    using var failedExtraction = new HttpClient(new FakeHandler(identity, """{"jsonrpc":"2.0","id":"miner-scan","error":{"message":"unit missing"}}"""));
    try { await UnitExtractor.ExtractAsync(failedExtraction, rpc, [ship], dcsProfile); throw new Exception("Failed unit was accepted."); }
    catch (InvalidDataException) { }
    var changedVersion = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "miner-scan", result = new { profile = dcsProfile, version = "3.0" } });
    using var restartedDcs = new HttpClient(new FakeHandler(identity, extractionResponse, changedVersion));
    try { await UnitExtractor.ExtractAsync(restartedDcs, rpc, [ship], dcsProfile); throw new Exception("DCS version change was accepted."); }
    catch (InvalidDataException) { }
    using var badDiagnostics = new HttpClient(new FakeHandler(identity, """{"jsonrpc":"2.0","id":"miner-scan","result":{"data":{"type":"PERRY"},"derived":[],"sanitization":{}}}"""));
    try { await UnitExtractor.ExtractAsync(badDiagnostics, rpc, [ship], dcsProfile); throw new Exception("Missing sanitization diagnostics were accepted."); }
    catch (InvalidDataException) { }

    var aircraft = new ExtractedUnit(new("planes", "Mod X", "X", "X", false, ""), Element("""
        {"type":"X","DisplayName":"X","Tasks":{"3":"CAS","1":"CAP"},"HumanRadio":{"frequency":250,"modulation":0},"panelRadio":{"1":{"channels":{"2":251,"1":250}}}}
        """), Element("""{"paintSchemes":[],"callsigns":{"1":{"2":"Two","1":"One"}},"payloadPresets":{"1":{"tasks":[],"pylons":{"2":{"num":2},"1":{"num":1}}}}}"""), diagnostics);
    var aircraftJson = BriefingRoomProjection.Project(aircraft);
    Assert(aircraftJson["tasks"]!.AsArray()[0]!.GetValue<string>() == "CAP" &&
        aircraftJson["callsigns"]!["1"]!.AsArray().Count == 2 &&
        aircraftJson["panelRadio"]![0]!["channels"]!.AsArray()[0]!.GetValue<int>() == 250 &&
        aircraftJson["payloadPresets"]![0]!["pylons"]!.AsArray().Count == 2,
        "Aircraft projection must normalize nested sparse and empty Lua tables.");

    var output = Path.Combine(root, "output");
    Directory.CreateDirectory(output);
    var plan = UnitExport.Prepare(extracted, dcsProfile, output, true);
    Assert(plan.Changes.Count == 2 && plan.PlaceholderCount == 1 && !Directory.Exists(Path.Combine(output, "Core")),
        "BR export must stage a unit file and flagged BRInfo placeholder without writing.");
    Setup.Apply(plan.Changes);
    var shipFile = Path.Combine(output, "Core", "BaseGame", "UnitShips.json");
    var infoFile = Path.Combine(output, "Core", "BaseGame", "UnitShipsBRInfo.json");
    Assert(File.Exists(shipFile) && File.Exists(infoFile) && File.ReadAllText(infoFile).Contains("\"families\": []"),
        "Base game unit and BRInfo files must be created together.");
    File.WriteAllText(infoFile, """[{"type":"PERRY","operators":{"USA":[1980,2020]},"families":["ShipFrigate"],"lowPolly":false},{"type":"Other","families":["ShipTransport"]}]""");
    File.WriteAllText(shipFile, """[{"type":"PERRY","displayName":"old","Operators":{"USA":[1980,2020]}},{"type":"Other","displayName":"other"}]""");
    plan = UnitExport.Prepare(extracted, dcsProfile, output, true);
    Assert(plan.PlaceholderCount == 0, "Curated BRInfo must not become placeholders.");
    Setup.Apply(plan.Changes);
    Assert(File.ReadAllText(infoFile).Contains("ShipFrigate") && File.ReadAllText(infoFile).Contains("Other") &&
        File.ReadAllText(infoFile).Contains("\"operators\"") &&
        !File.ReadAllText(shipFile).Contains("\"Operators\"") && !File.ReadAllText(shipFile).Contains("\"operators\"") &&
        File.ReadAllText(shipFile).Contains("other"),
        "Updates must retain curated BRInfo operators and unrelated units without putting operators in unit JSON.");
    using (var infoJson = JsonDocument.Parse(File.ReadAllText(infoFile)))
        Assert(infoJson.RootElement[0].EnumerateObject().Select(property => property.Name).Last() == "operators",
            "BRInfo operators must serialize last.");
    plan = UnitExport.Prepare(extracted, dcsProfile, output, false);
    Setup.Apply(plan.Changes);
    var rawFile = Path.Combine(output, "Core", "BaseGame", "UnitShips.raw.json");
    using (var raw = JsonDocument.Parse(File.ReadAllText(rawFile)))
        Assert(raw.RootElement.GetProperty("schemaVersion").GetInt32() == 1 &&
            raw.RootElement.GetProperty("units")[0].GetProperty("dcsVersion").GetString() == "2.9",
            "Raw snapshots must include their schema and per-unit DCS version.");
    var stale = UnitExport.Prepare(new("3.0", extracted.Units), dcsProfile, output, false);
    File.AppendAllText(rawFile, " ");
    try { Setup.Apply(stale.Changes); throw new Exception("Stale export was accepted."); }
    catch (IOException) { }
    Assert(File.ReadAllText(rawFile).EndsWith(' '), "Stale export must not overwrite the changed file.");
    var collisionUnits = new[] {
        new ExtractedUnit(ship with { Module = "A/B", SourcePath = "" }, shipData, Element("[]"), diagnostics),
        new ExtractedUnit(ship with { Module = "A_B", SourcePath = "" }, shipData, Element("[]"), diagnostics)
    };
    try { UnitExport.Prepare(new("2.9", collisionUnits), dcsProfile, output, true); throw new Exception("Colliding module folders were accepted."); }
    catch (InvalidDataException) { }
    var alias = new ExtractedUnit(ship with { Module = "BaseGame" }, shipData, Element("[]"), diagnostics);
    try { UnitExport.Prepare(new("2.9", [alias]), dcsProfile, output, true); throw new Exception("Existing base game folder collision was accepted."); }
    catch (InvalidDataException) { }
    var uncertainFolder = Path.Combine(output, "Mods", "A_B");
    Directory.CreateDirectory(uncertainFolder);
    File.WriteAllText(Path.Combine(uncertainFolder, "UnitShipsBRInfo.json"), """[{"type":"PERRY","families":["ShipFrigate"]}]""");
    try { UnitExport.Prepare(new("2.9", [collisionUnits[1]]), dcsProfile, output, true); throw new Exception("Unverifiable BRInfo folder was accepted."); }
    catch (InvalidDataException) { }
    var safeOutput = Path.Combine(root, "safe-exports");
    Directory.CreateDirectory(safeOutput);
    var savedBr = UnitExport.SaveNew(extracted, dcsProfile, safeOutput, true);
    Assert(savedBr.FileCount == 2 && Path.GetFileName(savedBr.Folder).StartsWith("DCSDataMinerExport-", StringComparison.Ordinal) &&
        File.Exists(Path.Combine(savedBr.Folder, "Core", "BaseGame", "UnitShips.json")) &&
        File.Exists(Path.Combine(savedBr.Folder, "Core", "BaseGame", "UnitShipsBRInfo.json")) &&
        File.ReadAllText(Path.Combine(savedBr.Folder, "Core", "BaseGame", "UnitShipsBRInfo.json")).Contains("\"operators\"") &&
        !File.ReadAllText(Path.Combine(savedBr.Folder, "Core", "BaseGame", "UnitShips.json")).Contains("\"operators\"") &&
        savedBr.MissingOperatorCount == 0,
        "BR exports must publish a complete isolated timestamped folder.");
    using (var savedInfo = JsonDocument.Parse(File.ReadAllText(Path.Combine(savedBr.Folder, "Core", "BaseGame", "UnitShipsBRInfo.json"))))
        Assert(savedInfo.RootElement[0].EnumerateObject().Select(property => property.Name).Last() == "operators",
            "New BRInfo operator data must serialize last.");
    var savedRaw = UnitExport.SaveNew(extracted, dcsProfile, safeOutput, false);
    Assert(savedRaw.Folder != savedBr.Folder &&
        File.Exists(Path.Combine(savedRaw.Folder, "Core", "BaseGame", "UnitShips.raw.json")) &&
        !Directory.EnumerateFiles(safeOutput, "*.data-miner-backup-*", SearchOption.AllDirectories).Any(),
        "Raw exports must also use a separate folder and must not create backups.");
    try { UnitExport.SaveNew(new("2.9", []), dcsProfile, safeOutput, false); throw new Exception("Invalid staged export was published."); }
    catch (InvalidDataException) { }
    Assert(Directory.GetDirectories(safeOutput, ".DCSDataMinerExport-staging-*").Length == 0 &&
        Directory.GetDirectories(safeOutput, "DCSDataMinerExport-*").Length == 2,
        "Failed staging must be cleaned without publishing a partial export.");
    var unknownData = Element("""{"type":"UNKNOWN","DisplayName":"Unknown","visual":{"shape":"unknown"}}""");
    var unknownUnit = new ExtractedUnit(ship with { Type = "UNKNOWN" }, unknownData, Element("[]"), diagnostics);
    var unknownBr = UnitExport.SaveNew(new("2.9", [unknownUnit]), dcsProfile, safeOutput, true);
    var unknownInfo = File.ReadAllText(Path.Combine(unknownBr.Folder, "Core", "BaseGame", "UnitShipsBRInfo.json"));
    Assert(unknownBr.MissingOperatorCount == 1 && unknownInfo.Contains("\"operators\": {}"),
        "Uncurated BRInfo must include an empty operators map and report the missing data.");
    Console.WriteLine("All extractor checks passed.");
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, true);
}

sealed class FakeHandler(params string[] responses) : HttpMessageHandler
{
    private readonly Queue<string> responses = new(responses);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responses.Dequeue(), Encoding.UTF8, "application/json")
        });
    }
}
