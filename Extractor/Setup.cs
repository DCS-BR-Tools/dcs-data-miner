using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Extractor;

public record FileChange(string Path, byte[]? Original, byte[]? Updated);
public record SetupCheck(string Name, string Summary, bool NeedsAttention);
public record SetupReport(List<string> Messages, List<FileChange> Changes)
{
    public List<SetupCheck> Checks { get; init; } = [];
}

public static class Setup
{
    private const string GuiHook = "PelicanDataMinerGameGUI.lua";
    private const string MissionHook = "PelicanDataMinerMission.lua";
    private const string Begin = "-- BEGIN DCS DATA MINER";
    private const string End = "-- END DCS DATA MINER";
    private const string SanitizationMarker = "--Sanitize Mission Scripting environment";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static SetupReport Inspect(string profile, string installation, string hooksDirectory)
    {
        var messages = new List<string>();
        var changes = new List<FileChange>();
        var checks = new List<SetupCheck>();
        if (string.IsNullOrWhiteSpace(profile) || !Directory.Exists(profile))
        {
            messages.Add("Select an existing DCS Saved Games profile.");
            checks.Add(new("Saved Games profile", "Select an existing profile.", true));
            return new(messages, changes) { Checks = checks };
        }

        var dll = Path.Combine(profile, "Mods", "tech", "Pelican", "bin", "pelican.dll");
        var dllExists = File.Exists(dll);
        messages.Add(dllExists
            ? $"Pelican DLL found: {dll} (version and compatibility not verified)."
            : $"Pelican DLL missing: {dll}. Install a compatible Pelican DLL before repairing hooks.");
        checks.Add(new("Pelican", dllExists ? "DLL found; compatibility not verified." : "DLL missing; install Pelican separately.", !dllExists));

        var hooks = Path.Combine(profile, "Scripts", "Hooks");
        var conflictingHooks = Directory.Exists(hooks)
            ? Directory.EnumerateFiles(hooks, "*.lua").Where(path =>
                !Path.GetFileName(path).Equals(GuiHook, StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(File.ReadAllText(path), @"\bport\s*=\s*1234\b")).ToArray()
            : [];
        if (conflictingHooks.Length > 0)
        {
            messages.Add("Other GUI hooks may use port 1234; resolve the conflict manually before installing the miner GUI hook: " + string.Join(", ", conflictingHooks));
            checks.Add(new("GUI hook", "Possible port conflict; review manually.", true));
        }
        else
            InspectHook(Path.Combine(hooks, GuiHook), Path.Combine(hooksDirectory, GuiHook), "GUI hook", dllExists, messages, changes, checks);

        InspectHook(Path.Combine(profile, "Scripts", MissionHook), Path.Combine(hooksDirectory, MissionHook), "Mission hook", dllExists, messages, changes, checks);

        if (string.IsNullOrWhiteSpace(installation) || !Directory.Exists(installation))
        {
            messages.Add("Select the DCS installation used with this profile to check mission scripting.");
            checks.Add(new("Mission scripting", "Select the DCS installation to check it.", true));
            return new(messages, changes) { Checks = checks };
        }

        var scriptPath = Path.Combine(installation, "Scripts", "MissionScripting.lua");
        if (!File.Exists(scriptPath))
        {
            messages.Add($"Mission scripting file not found: {scriptPath}");
            checks.Add(new("Mission scripting", "File not found; check the installation folder.", true));
            return new(messages, changes) { Checks = checks };
        }

        var bytes = File.ReadAllBytes(scriptPath);
        var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        string text;
        try { text = StrictUtf8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)); }
        catch (DecoderFallbackException)
        {
            messages.Add($"Cannot safely edit non-UTF-8 mission scripting file: {scriptPath}");
            checks.Add(new("Mission scripting", "Unsupported encoding; review manually.", true));
            return new(messages, changes) { Checks = checks };
        }

        var markerMatches = Regex.Matches(text, @"(?m)^" + Regex.Escape(SanitizationMarker) + @"\s*\r?$");
        var marker = markerMatches.Count == 1 ? markerMatches[0].Index : -1;
        var begin = text.IndexOf(Begin, StringComparison.Ordinal);
        var end = text.IndexOf(End, StringComparison.Ordinal);
        var block = CreateBlock(text.Contains("\r\n") ? "\r\n" : "\n");
        var exactBlock = text.IndexOf(block, StringComparison.Ordinal);
        var initialization = Regex.Match(text, @"(?m)^\s*dofile\s*\(\s*['""]Scripts/ScriptingSystem\.lua['""]\s*\)");
        if (marker < 0 || !initialization.Success || initialization.Index >= marker)
        {
            messages.Add($"Cannot safely locate a unique sanitization marker in {scriptPath}; inspect it manually.");
            checks.Add(new("Mission scripting", "Unrecognized file; review manually.", true));
        }
        else if (begin >= 0 || end >= 0 || Regex.IsMatch(text, @"Pelican\w*Mission\.lua", RegexOptions.IgnoreCase))
        {
            var missionReferences = Regex.Matches(text, @"Pelican\w*Mission\.lua", RegexOptions.IgnoreCase);
            if (begin == exactBlock && exactBlock >= 0 && end == exactBlock + block.Length - End.Length &&
                end < marker && text.LastIndexOf(Begin, StringComparison.Ordinal) == begin &&
                text.LastIndexOf(End, StringComparison.Ordinal) == end &&
                missionReferences.Count == 1 && missionReferences[0].Value.Equals(MissionHook, StringComparison.OrdinalIgnoreCase))
            {
                messages.Add($"Mission scripting loader found before sanitization: {scriptPath}");
                checks.Add(new("Mission scripting", "Miner loader found before sanitization.", false));
            }
            else
            {
                messages.Add($"Mission scripting already refers to the miner or has an altered loader; inspect it manually: {scriptPath}");
                checks.Add(new("Mission scripting", "Existing or modified loader; review manually.", true));
            }
        }
        else if (!dllExists)
        {
            messages.Add("Mission scripting loader is missing; install Pelican before adding it.");
            checks.Add(new("Mission scripting", "Loader missing; install Pelican first.", true));
        }
        else
        {
            var newline = text.Contains("\r\n") ? "\r\n" : "\n";
            var updated = StrictUtf8.GetBytes(text.Insert(marker, block + newline + newline));
            if (bom) updated = Encoding.UTF8.Preamble.ToArray().Concat(updated).ToArray();
            changes.Add(new(scriptPath, bytes, updated));
            messages.Add($"Mission scripting loader missing: {scriptPath}");
            checks.Add(new("Mission scripting", "Loader missing; repair available.", true));
        }
        return new(messages, changes) { Checks = checks };
    }

    private static string CreateBlock(string newline) => string.Join(newline,
        Begin,
        "do",
        "    local path = lfs.writedir() .. 'Scripts/PelicanDataMinerMission.lua'",
        "    local file = io.open(path, 'r')",
        "    if file then",
        "        file:close()",
        "        dofile(path)",
        "    end",
        "end",
        End);

    private static void InspectHook(string destination, string source, string name, bool canInstall, List<string> messages, List<FileChange> changes, List<SetupCheck> checks)
    {
        if (!File.Exists(source))
        {
            messages.Add($"Bundled hook missing: {source}. Rebuild or reinstall the extractor.");
            checks.Add(new(name, "Bundled hook missing; rebuild or reinstall the extractor.", true));
            return;
        }
        var expected = File.ReadAllBytes(source);
        var existing = File.Exists(destination) ? File.ReadAllBytes(destination) : null;
        if (existing != null && existing.SequenceEqual(expected))
        {
            messages.Add($"Hook matches: {destination}");
            checks.Add(new(name, "Hook matches the bundled version.", false));
        }
        else
        {
            messages.Add($"Hook {(existing == null ? "missing" : "differs")}: {destination}");
            checks.Add(new(name, $"{(existing == null ? "Hook missing" : "Hook differs")}; {(canInstall ? "repair available" : "install Pelican first")}.", true));
            if (canInstall) changes.Add(new(destination, existing, expected));
        }
    }

    public static SetupReport InspectUninstall(string profile, string hooksDirectory, string installation = "", bool removeMissionLoader = false)
    {
        var messages = new List<string>();
        var changes = new List<FileChange>();
        if (string.IsNullOrWhiteSpace(profile) || !Directory.Exists(profile))
        {
            messages.Add("Select an existing DCS Saved Games profile.");
            return new(messages, changes);
        }

        InspectUninstallHook(Path.Combine(profile, "Scripts", "Hooks", GuiHook), Path.Combine(hooksDirectory, GuiHook), messages, changes);
        InspectUninstallHook(Path.Combine(profile, "Scripts", MissionHook), Path.Combine(hooksDirectory, MissionHook), messages, changes);
        if (!removeMissionLoader)
        {
            messages.Add("MissionScripting.lua is not changed. Any miner loader remains and can load a mission hook if one is present in this or another profile. Other loaders may fail if the hook is removed.");
            return new(messages, changes);
        }

        if (string.IsNullOrWhiteSpace(installation) || !Directory.Exists(installation))
        {
            messages.Add("Select the DCS installation to remove its mission loader, or uncheck that option.");
            return new(messages, []);
        }
        var scriptPath = Path.Combine(installation, "Scripts", "MissionScripting.lua");
        if (!File.Exists(scriptPath))
        {
            messages.Add($"Mission scripting file not found: {scriptPath}");
            return new(messages, []);
        }
        var bytes = File.ReadAllBytes(scriptPath);
        var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        string text;
        try { text = StrictUtf8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)); }
        catch (DecoderFallbackException)
        {
            messages.Add($"Cannot safely edit non-UTF-8 mission scripting file: {scriptPath}");
            return new(messages, []);
        }

        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var block = CreateBlock(newline) + newline + newline;
        var index = text.IndexOf(block, StringComparison.Ordinal);
        if (index >= 0 && (index == 0 || text[index - 1] == '\n') &&
            text.IndexOf(Begin, StringComparison.Ordinal) == index &&
            text.LastIndexOf(Begin, StringComparison.Ordinal) == index &&
            text.IndexOf(End, StringComparison.Ordinal) == text.LastIndexOf(End, StringComparison.Ordinal) &&
            text.IndexOf(MissionHook, StringComparison.OrdinalIgnoreCase) == text.LastIndexOf(MissionHook, StringComparison.OrdinalIgnoreCase))
        {
            var updated = StrictUtf8.GetBytes(text.Remove(index, block.Length));
            if (bom) updated = Encoding.UTF8.Preamble.ToArray().Concat(updated).ToArray();
            changes.Add(new(scriptPath, bytes, updated));
            messages.Add($"Remove the shared miner mission loader from: {scriptPath}");
        }
        else if (text.Contains(Begin, StringComparison.Ordinal) || text.Contains(End, StringComparison.Ordinal) ||
                 text.Contains(MissionHook, StringComparison.OrdinalIgnoreCase))
        {
            messages.Add($"Miner mission loader is modified or unrecognized; inspect it manually: {scriptPath}");
            return new(messages, []);
        }
        else
            messages.Add($"Miner mission loader not found: {scriptPath}");
        return new(messages, changes);
    }

    private static void InspectUninstallHook(string destination, string source, List<string> messages, List<FileChange> changes)
    {
        if (!File.Exists(destination))
        {
            messages.Add($"Miner hook not found: {destination}");
            return;
        }
        if (!File.Exists(source))
        {
            messages.Add($"Cannot verify hook because the bundled copy is missing: {destination}");
            return;
        }
        var existing = File.ReadAllBytes(destination);
        if (!existing.SequenceEqual(File.ReadAllBytes(source)))
        {
            messages.Add($"Miner hook differs from the bundled copy and will be kept; inspect it manually: {destination}");
            return;
        }
        changes.Add(new(destination, existing, null));
        messages.Add($"Remove miner hook: {destination}");
    }

    public static void Apply(IReadOnlyList<FileChange> changes)
    {
        foreach (var change in changes)
        {
            var current = File.Exists(change.Path) ? File.ReadAllBytes(change.Path) : null;
            if ((current == null) != (change.Original == null) ||
                (current != null && !current.SequenceEqual(change.Original!)))
                throw new IOException($"File changed since inspection; inspect again: {change.Path}");
        }
        foreach (var change in changes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(change.Path)!);
            if (change.Original != null)
            {
                var backup = change.Path + ".data-miner-backup-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N");
                using var backupFile = new FileStream(backup, FileMode.CreateNew, FileAccess.Write);
                backupFile.Write(change.Original);
            }
            if (change.Updated == null)
                File.Delete(change.Path);
            else
                File.WriteAllBytes(change.Path, change.Updated);
        }
    }
}
