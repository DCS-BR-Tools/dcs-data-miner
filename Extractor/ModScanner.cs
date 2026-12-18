using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Globalization;

namespace Extractor;

public record ModCandidate(string Id, IReadOnlySet<string> Categories,
    IReadOnlySet<string> InstallationCategories, bool HasUncertainSources);
public record ModDiscoveryResult(List<ModCandidate> Mods, int MissingOriginCount,
    IReadOnlySet<string> UnassignedCategories, string Profile);
public record ScannedUnit(string Category, string Module, string Type, string DisplayName, bool UncertainSource, string SourcePath);
public record UnitScanResult(List<ScannedUnit> Units, int MissingTypeCount, int ExcludedInstallationCount,
    int ExcludedOtherSourcesCount);

public static class ModScanner
{
    private static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };
    private static readonly Uri RpcUri = new("http://127.0.0.1:1234/rpc?env=default");
    internal static readonly IReadOnlyDictionary<string, string> Sources = new Dictionary<string, string>
    {
        ["planes"] = "me_db_api.db.Units.Planes.Plane",
        ["helicopters"] = "me_db.db.Units.Helicopters.Helicopter",
        ["vehicles"] = "me_db.db.Units.Cars.Car",
        ["ships"] = "me_db.db.Units.Ships.Ship"
    };

    private const string DiscoveryScript = """
        local sources = {
            planes = me_db_api.db.Units.Planes.Plane,
            helicopters = me_db.db.Units.Helicopters.Helicopter,
            vehicles = me_db.db.Units.Cars.Car,
            ships = me_db.db.Units.Ships.Ship
        }
        for _, name in ipairs({"planes", "helicopters", "vehicles", "ships"}) do
            if type(sources[name]) ~= "table" then error("Missing DCS unit category: " .. name) end
        end
        local modules, missingOrigin, unassignedCategories = {}, 0, {}
        for category, units in pairs(sources) do
            for _, unit in pairs(units) do
                if type(unit) == "table" then
                    local origin = unit._origin
                    if type(origin) == "string" and origin:find("%S") then
                        local module = modules[origin]
                        if not module then
                            module = { categories = {} }
                            modules[origin] = module
                        end
                        local sources = module.categories[category]
                        if not sources then
                            sources = { paths = {}, missing = false }
                            module.categories[category] = sources
                        end
                        if type(unit._file) == "string" and unit._file:find("%S") then
                            sources.paths[unit._file] = true
                        else
                            sources.missing = true
                        end
                    else
                        missingOrigin = missingOrigin + 1
                        unassignedCategories[category] = true
                    end
                end
            end
        end
        return { modules = modules, missingOrigin = missingOrigin, unassignedCategories = unassignedCategories, profile = lfs.writedir() }
        """;

    public static Task<ModDiscoveryResult> DiscoverAsync() => DiscoverAsync(Client, RpcUri);

    internal static async Task<ModDiscoveryResult> DiscoverAsync(HttpClient client, Uri rpcUri)
    {
        var result = await CallAsync(client, rpcUri, DiscoveryScript);
        if (result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("modules", out var modules) ||
            !result.TryGetProperty("profile", out var profileElement) || profileElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(profileElement.GetString()) ||
            !result.TryGetProperty("unassignedCategories", out var unassignedElement) ||
            !result.TryGetProperty("missingOrigin", out var missing) || missing.ValueKind != JsonValueKind.Number ||
            !missing.TryGetInt32(out var missingCount) || missingCount < 0)
            throw new InvalidDataException("DCS returned an invalid module scan result.");
        var profile = profileElement.GetString()!;
        var unassignedCategories = new HashSet<string>(StringComparer.Ordinal);
        if (unassignedElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var category in unassignedElement.EnumerateObject())
            {
                if (!Sources.ContainsKey(category.Name) || category.Value.ValueKind != JsonValueKind.True)
                    throw new InvalidDataException("DCS returned an invalid unassigned unit category.");
                unassignedCategories.Add(category.Name);
            }
        }
        else if (unassignedElement.ValueKind != JsonValueKind.Array || unassignedElement.GetArrayLength() != 0)
            throw new InvalidDataException("DCS returned invalid unassigned unit categories.");
        if ((missingCount == 0) != (unassignedCategories.Count == 0))
            throw new InvalidDataException("DCS returned inconsistent unassigned unit metadata.");
        if (modules.ValueKind == JsonValueKind.Array && modules.GetArrayLength() == 0)
            return new([], missingCount, unassignedCategories, profile);
        if (modules.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("DCS returned an invalid module list.");

        var candidates = new List<ModCandidate>();
        foreach (var module in modules.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(module.Name) || module.Value.ValueKind != JsonValueKind.Object ||
                !module.Value.TryGetProperty("categories", out var categories) || categories.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("DCS returned invalid module metadata.");
            var categorySet = new HashSet<string>(StringComparer.Ordinal);
            var installationCategories = new HashSet<string>(StringComparer.Ordinal);
            var uncertain = false;
            foreach (var category in categories.EnumerateObject())
            {
                if (!Sources.ContainsKey(category.Name) || category.Value.ValueKind != JsonValueKind.Object ||
                    !category.Value.TryGetProperty("paths", out var paths) ||
                    !category.Value.TryGetProperty("missing", out var missingPath) ||
                    missingPath.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException("DCS returned an unrecognized unit category.");
                var hasSource = false;
                if (missingPath.GetBoolean())
                {
                    uncertain = true;
                    hasSource = true;
                    categorySet.Add(category.Name);
                }
                if (paths.ValueKind == JsonValueKind.Object)
                {
                    foreach (var path in paths.EnumerateObject())
                    {
                        if (path.Value.ValueKind != JsonValueKind.True)
                            throw new InvalidDataException("DCS returned invalid source path metadata.");
                        hasSource = true;
                        var source = ClassifySource(path.Name, profile);
                        if (source == SourceKind.Installation)
                            installationCategories.Add(category.Name);
                        else
                        {
                            categorySet.Add(category.Name);
                            uncertain |= source == SourceKind.Unknown;
                        }
                    }
                }
                else if (paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() != 0)
                    throw new InvalidDataException("DCS returned invalid source paths.");
                if (!hasSource) throw new InvalidDataException("DCS returned a category without source information.");
            }
            if (categorySet.Count == 0 && installationCategories.Count == 0)
                throw new InvalidDataException("DCS returned a module without unit categories.");
            candidates.Add(new(module.Name, categorySet, installationCategories, uncertain));
        }
        return new(candidates.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList(), missingCount, unassignedCategories, profile);
    }

    public static Task<UnitScanResult> ScanAsync(IReadOnlyCollection<string> modules,
        IReadOnlyCollection<string> installationModules, IReadOnlyCollection<string> categories, string profile,
        bool includeUnassigned = false) =>
        ScanAsync(Client, RpcUri, modules, installationModules, categories, profile, includeUnassigned);

    internal static async Task<UnitScanResult> ScanAsync(HttpClient client, Uri rpcUri,
        IReadOnlyCollection<string> modules, IReadOnlyCollection<string> installationModules,
        IReadOnlyCollection<string> categories, string profile, bool includeUnassigned = false)
    {
        if ((modules.Count == 0 && installationModules.Count == 0 && !includeUnassigned) || categories.Count == 0 ||
            string.IsNullOrWhiteSpace(profile) ||
            modules.Any(string.IsNullOrWhiteSpace) || installationModules.Any(string.IsNullOrWhiteSpace) ||
            categories.Any(category => !Sources.ContainsKey(category)))
            throw new ArgumentException("Select at least one module and a supported unit category.");

        var selected = modules.ToHashSet(StringComparer.Ordinal);
        var selectedInstallation = installationModules.ToHashSet(StringComparer.Ordinal);
        var selectedOrigins = selected.Concat(selectedInstallation).ToHashSet(StringComparer.Ordinal);
        var units = new List<ScannedUnit>();
        var missingCount = 0;
        var excludedCount = 0;
        var excludedOtherCount = 0;
        foreach (var category in categories.Distinct(StringComparer.Ordinal))
        {
            var result = await CallAsync(client, rpcUri, BuildUnitScript(category, selectedOrigins, includeUnassigned));
            if (result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty("units", out var rows) || rows.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"DCS returned an invalid {category} scan result.");
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object ||
                    !row.TryGetProperty("module", out var module) || module.ValueKind != JsonValueKind.String ||
                    !row.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
                    !row.TryGetProperty("displayName", out var display) || display.ValueKind != JsonValueKind.String ||
                    !row.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String ||
                    !(selectedOrigins.Contains(module.GetString()!) || (includeUnassigned && module.GetString() == "")))
                    throw new InvalidDataException($"DCS returned an invalid {category} unit.");
                var unassigned = module.GetString() == "";
                var source = ClassifySource(path.GetString()!, profile);
                if (!unassigned && source == SourceKind.Installation && !selectedInstallation.Contains(module.GetString()!))
                {
                    excludedCount = checked(excludedCount + 1);
                    continue;
                }
                if (!unassigned && source != SourceKind.Installation && !selected.Contains(module.GetString()!))
                {
                    excludedOtherCount = checked(excludedOtherCount + 1);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(type.GetString()))
                {
                    missingCount = checked(missingCount + 1);
                    continue;
                }
                units.Add(new(category, module.GetString()!, type.GetString()!, display.GetString()!, source == SourceKind.Unknown, path.GetString()!));
            }
        }
        return new(units.OrderBy(u => u.Category, StringComparer.Ordinal)
            .ThenBy(u => u.Module, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.Type, StringComparer.OrdinalIgnoreCase).ToList(), missingCount, excludedCount, excludedOtherCount);
    }

    internal static string BuildUnitScript(string category, IReadOnlyCollection<string> modules, bool includeUnassigned = false)
    {
        if (!Sources.TryGetValue(category, out var source))
            throw new ArgumentException("Unsupported unit category.", nameof(category));
        var wanted = string.Join(", ", modules.Select(module => $"[{LuaString(module)}] = true"));
        var allowUnassigned = includeUnassigned ? "true" : "false";
        return $$"""
            local source = {{source}}
            if type(source) ~= "table" then error("Missing DCS unit category") end
            local wanted = { {{wanted}} }
            local includeUnassigned = {{allowUnassigned}}
            local units = {}
            for _, unit in pairs(source) do
                if type(unit) == "table" then
                    local origin = unit._origin
                    local hasOrigin = type(origin) == "string" and origin:find("%S")
                    if (hasOrigin and wanted[origin]) or (not hasOrigin and includeUnassigned) then
                        local unitType = type(unit.type) == "string" and unit.type or ""
                        local displayName = type(unit.DisplayName) == "string" and unit.DisplayName:find("%S") and unit.DisplayName or unitType
                        local path = type(unit._file) == "string" and unit._file or ""
                        units[#units + 1] = { module = hasOrigin and origin or "", type = unitType, displayName = displayName, path = path }
                    end
                end
            end
            return { units = units }
            """;
    }

    internal enum SourceKind { Installation, Profile, Unknown }

    internal static SourceKind ClassifySource(string path, string profile)
    {
        var normalized = path.Replace('\\', '/').Trim();
        var profilePath = profile.Replace('\\', '/').Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Split('/').Any(part => part == ".."))
            return SourceKind.Unknown;
        if (!string.IsNullOrWhiteSpace(profilePath) &&
            normalized.StartsWith(profilePath + "/", StringComparison.OrdinalIgnoreCase))
            return SourceKind.Profile;
        if (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
        if (normalized.StartsWith("Mods/", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("CoreMods/", StringComparison.OrdinalIgnoreCase))
            return SourceKind.Installation;
        return SourceKind.Unknown;
    }

    internal static string LuaString(string value) =>
        "\"" + string.Concat(Encoding.UTF8.GetBytes(value).Select(b => "\\" + b.ToString("D3", CultureInfo.InvariantCulture))) + "\"";

    internal static async Task<JsonElement> CallAsync(HttpClient client, Uri uri, string script, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync(uri,
            new { jsonrpc = "2.0", method = "ping", @params = new[] { script, "default" }, id = "miner-scan" }, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("jsonrpc", out var protocol) || protocol.ValueKind != JsonValueKind.String ||
            protocol.GetString() != "2.0" ||
            !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() != "miner-scan")
            throw new InvalidDataException("DCS returned an invalid RPC response.");
        if (root.TryGetProperty("error", out var rpcError))
            throw new InvalidDataException($"DCS RPC failed: {rpcError}");
        if (!root.TryGetProperty("result", out var result))
            throw new InvalidDataException("DCS RPC response has no result.");
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("error", out var luaError))
            throw new InvalidDataException($"DCS Lua query failed: {luaError}");
        return result.Clone();
    }
}
