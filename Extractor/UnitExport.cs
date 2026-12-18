using System.IO;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Extractor;

public record UnitExportPlan(IReadOnlyList<FileChange> Changes, int PlaceholderCount, int MissingOperatorCount, int SanitizedValues);
public record SavedUnitExport(string Folder, int FileCount, int PlaceholderCount, int MissingOperatorCount, int SanitizedValues);

public static class UnitExport
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly IReadOnlyDictionary<string, string> FileNames = new Dictionary<string, string>
    {
        ["planes"] = "UnitPlanes",
        ["helicopters"] = "UnitHelicopters",
        ["vehicles"] = "UnitCars",
        ["ships"] = "UnitShips"
    };

    public static UnitExportPlan Prepare(ExtractionSnapshot snapshot, string profile, string outputFolder, bool briefingRoom)
    {
        if (snapshot.Units.Count == 0 || string.IsNullOrWhiteSpace(snapshot.DcsVersion))
            throw new InvalidDataException("There is no complete extraction to export.");
        if (string.IsNullOrWhiteSpace(outputFolder) || !Directory.Exists(outputFolder))
            throw new DirectoryNotFoundException("Choose an existing output folder.");
        var root = Path.GetFullPath(outputFolder);
        var groups = snapshot.Units.GroupBy(unit =>
            (Section: string.IsNullOrEmpty(unit.Selection.Module) ||
                ModScanner.ClassifySource(unit.Selection.SourcePath, profile) == ModScanner.SourceKind.Installation ? "Core" : "Mods",
             unit.Selection.Module)).ToArray();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<FileChange>();
        var placeholderCount = 0;
        var missingOperatorCount = 0;
        var sanitizedValues = 0;
        foreach (var group in groups)
        {
            var section = Path.Combine(root, group.Key.Section);
            var folder = Path.Combine(section, FolderName(group.Key.Module));
            if (!folders.Add(folder))
                throw new InvalidDataException($"Multiple module IDs map to the same folder: {folder}");
            RejectLink(section);
            RejectLink(folder);
            ValidateExistingFolder(folder, group.Key.Module);
            foreach (var category in group.GroupBy(unit => unit.Selection.Category))
            {
                if (!FileNames.TryGetValue(category.Key, out var fileName))
                    throw new InvalidDataException($"Unsupported unit category: {category.Key}.");
                var selected = category.OrderBy(unit => unit.Selection.Type, StringComparer.Ordinal).ToArray();
                if (selected.GroupBy(unit => unit.Selection.Type, StringComparer.Ordinal).Any(items => items.Count() > 1))
                    throw new InvalidDataException($"Duplicate unit types in {folder}, {category.Key}.");
                foreach (var unit in selected)
                {
                    foreach (var stat in unit.Sanitization.EnumerateObject())
                    {
                        if (!stat.Value.TryGetInt32(out var count) || count < 0)
                            throw new InvalidDataException($"Invalid sanitization diagnostics for {unit.Selection.Type}.");
                        sanitizedValues = checked(sanitizedValues + count);
                    }
                }
                if (briefingRoom)
                {
                    var path = Path.Combine(folder, fileName + ".json");
                    var original = Read(path);
                    var existing = ReadArray(original, path);
                    ValidateModules(existing, group.Key.Module, path);
                    var projected = selected.Select(BriefingRoomProjection.Project).ToArray();
                    Merge(existing, projected, path);
                    AddChange(changes, path, original, existing);

                    path = Path.Combine(folder, fileName + "BRInfo.json");
                    original = Read(path);
                    existing = ReadArray(original, path);
                    var existingTypes = Index(existing, path);
                    var isMod = group.Key.Section == "Mods";
                    foreach (var unit in selected)
                    {
                        JsonObject info;
                        if (existingTypes.TryGetValue(unit.Selection.Type, out var existingPosition))
                        {
                            info = (JsonObject)existing[existingPosition]!;
                            if (info["families"] == null || info["families"] is JsonArray { Count: 0 })
                                placeholderCount++;
                        }
                        else
                        {
                            info = new JsonObject
                            {
                                ["type"] = unit.Selection.Type,
                                ["families"] = new JsonArray(),
                                ["lowPolly"] = false
                            };
                            info[category.Key is "planes" or "helicopters" ? "playerControllable" : "immovable"] = false;
                            existing.Add(info);
                            existingTypes.Add(unit.Selection.Type, existing.Count - 1);
                            placeholderCount++;
                        }
                        var existingOperators = info["operators"];
                        if (existingOperators is JsonObject { Count: > 0 }) continue;
                        if (existingOperators != null && existingOperators is not JsonObject)
                            throw new InvalidDataException($"Invalid operators in BRInfo for {unit.Selection.Type}.");
                        var operators = OperatorCatalog.Find(unit.Selection.Type, isMod);
                        if (operators == null)
                        {
                            info["operators"] = new JsonObject();
                            missingOperatorCount++;
                        }
                        else
                            info["operators"] = operators;
                    }
                    foreach (var info in existing.OfType<JsonObject>())
                        MoveOperatorsLast(info);
                    AddChange(changes, path, original, existing);
                }
                else
                {
                    var path = Path.Combine(folder, fileName + ".raw.json");
                    var original = Read(path);
                    JsonObject document;
                    if (original == null)
                        document = new JsonObject { ["schemaVersion"] = 1, ["module"] = group.Key.Module, ["category"] = category.Key, ["units"] = new JsonArray() };
                    else
                    {
                        document = Parse(original, path) as JsonObject
                            ?? throw new InvalidDataException($"Invalid raw snapshot: {path}");
                        if (document["schemaVersion"]?.GetValue<int>() != 1 ||
                            document["module"]?.GetValue<string>() != group.Key.Module ||
                            document["category"]?.GetValue<string>() != category.Key || document["units"] is not JsonArray)
                            throw new InvalidDataException($"Incompatible raw snapshot: {path}");
                    }
                    var units = (JsonArray)document["units"]!;
                    var extracted = selected.Select(unit => new JsonObject
                    {
                        ["type"] = unit.Selection.Type,
                        ["dcsVersion"] = snapshot.DcsVersion,
                        ["sourcePath"] = unit.Selection.SourcePath,
                        ["uncertainSource"] = unit.Selection.UncertainSource,
                        ["data"] = JsonNode.Parse(unit.Data.GetRawText()),
                        ["derived"] = JsonNode.Parse(unit.Derived.GetRawText()),
                        ["sanitization"] = JsonNode.Parse(unit.Sanitization.GetRawText())
                    }).ToArray();
                    Merge(units, extracted, path);
                    AddChange(changes, path, original, document);
                }
            }
        }
        return new(changes, placeholderCount, missingOperatorCount, sanitizedValues);
    }

    public static SavedUnitExport SaveNew(ExtractionSnapshot snapshot, string profile, string parentFolder, bool briefingRoom)
    {
        if (string.IsNullOrWhiteSpace(parentFolder) || !Directory.Exists(parentFolder))
            throw new DirectoryNotFoundException("Choose an existing parent folder for the export.");
        var parent = Path.GetFullPath(parentFolder);
        RejectLink(parent);
        var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var finalFolder = Path.Combine(parent, $"DCSDataMinerExport-{timestamp}-{Guid.NewGuid():N}");
        var stagingFolder = Path.Combine(parent, $".DCSDataMinerExport-staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingFolder);
        try
        {
            var plan = Prepare(snapshot, profile, stagingFolder, briefingRoom);
            foreach (var change in plan.Changes)
            {
                if (change.Original != null || change.Updated == null)
                    throw new InvalidDataException("A new export unexpectedly contains an existing or deleted file.");
                var fullPath = Path.GetFullPath(change.Path);
                var prefix = Path.GetFullPath(stagingFolder) + Path.DirectorySeparatorChar;
                if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("An export path escaped its staging folder.");
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                using var file = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(change.Updated);
            }
            Directory.Move(stagingFolder, finalFolder);
            return new(finalFolder, plan.Changes.Count, plan.PlaceholderCount, plan.MissingOperatorCount, plan.SanitizedValues);
        }
        catch
        {
            if (Directory.Exists(stagingFolder)) Directory.Delete(stagingFolder, true);
            throw;
        }
    }

    private static string FolderName(string module)
    {
        if (module.Length == 0) return "BaseGame";
        var name = new string(module.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray());
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.EndsWith(' ') || name.EndsWith('.') ||
            Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase))
            throw new InvalidDataException($"Module ID cannot be safely used as a folder name: {module}");
        return name;
    }

    private static void RejectLink(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Export does not follow links inside the output folder: {path}");
    }

    private static byte[]? Read(string path)
    {
        RejectLink(path);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    private static void ValidateExistingFolder(string folder, string module)
    {
        var knownOwner = false;
        var hasInfo = false;
        foreach (var name in FileNames.Values)
        {
            var path = Path.Combine(folder, name + ".json");
            var bytes = Read(path);
            if (bytes != null)
            {
                var units = ReadArray(bytes, path);
                ValidateModules(units, module, path);
                knownOwner |= units.Count > 0;
            }
            path = Path.Combine(folder, name + ".raw.json");
            bytes = Read(path);
            if (bytes != null && (Parse(bytes, path) is not JsonObject document ||
                document["module"] is not JsonValue value || !value.TryGetValue<string>(out var existing) || existing != module))
                throw new InvalidDataException($"A raw snapshot in {path} belongs to a different or unknown module.");
            knownOwner |= bytes != null;
            path = Path.Combine(folder, name + "BRInfo.json");
            RejectLink(path);
            hasInfo |= File.Exists(path);
        }
        if (hasInfo && !knownOwner)
            throw new InvalidDataException($"Cannot verify which module owns the existing BRInfo in {folder}. Export to a separate folder for manual review.");
    }

    private static JsonNode? Parse(byte[] bytes, string path)
    {
        try { return JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')); }
        catch (JsonException ex) { throw new InvalidDataException($"Invalid JSON in {path}: {ex.Message}", ex); }
    }

    private static JsonArray ReadArray(byte[]? bytes, string path) =>
        bytes == null ? new JsonArray() : Parse(bytes, path) as JsonArray
            ?? throw new InvalidDataException($"Expected an array in {path}.");

    private static Dictionary<string, int> Index(JsonArray array, string path)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject obj || obj["type"] is not JsonValue value ||
                !value.TryGetValue<string>(out var type) || string.IsNullOrWhiteSpace(type) || !index.TryAdd(type, i))
                throw new InvalidDataException($"Missing or duplicate unit type in {path}.");
        }
        return index;
    }

    private static void ValidateModules(JsonArray array, string module, string path)
    {
        foreach (var entry in array)
        {
            if (entry is not JsonObject obj ||
                (obj["module"] == null ? module.Length != 0 :
                    obj["module"] is not JsonValue value || !value.TryGetValue<string>(out var existing) || existing != module))
                throw new InvalidDataException($"A unit in {path} belongs to a different module.");
        }
    }

    private static void Merge(JsonArray target, IEnumerable<JsonObject> updates, string path)
    {
        var index = Index(target, path);
        foreach (var update in updates)
        {
            var type = update["type"]!.GetValue<string>();
            if (index.TryGetValue(type, out var position))
            {
                target[position] = update;
            }
            else target.Add(update);
        }
    }

    private static void MoveOperatorsLast(JsonObject info)
    {
        if (!info.TryGetPropertyValue("operators", out var operators)) return;
        info.Remove("operators");
        info["operators"] = operators;
    }

    private static void AddChange(List<FileChange> changes, string path, byte[]? original, JsonNode content)
    {
        var updated = Encoding.UTF8.GetBytes(content.ToJsonString(JsonOptions) + Environment.NewLine);
        if (original != null && original.SequenceEqual(updated)) return;
        changes.Add(new(path, original, updated));
    }
}
