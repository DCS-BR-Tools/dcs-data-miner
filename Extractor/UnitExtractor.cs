using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Extractor;

public record ExtractedUnit(ScannedUnit Selection, JsonElement Data, JsonElement Derived, JsonElement Sanitization);
public record ExtractionSnapshot(string DcsVersion, IReadOnlyList<ExtractedUnit> Units);
public record ExtractionProgress(int Completed, int Total, string Unit);

public static class UnitExtractor
{
    private static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(90)
    };
    private static readonly Uri RpcUri = new("http://127.0.0.1:1234/rpc?env=default");

    public static Task<ExtractionSnapshot> ExtractAsync(IReadOnlyCollection<ScannedUnit> units, string profile,
        IProgress<ExtractionProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ExtractAsync(Client, RpcUri, units, profile, progress, cancellationToken);

    internal static async Task<ExtractionSnapshot> ExtractAsync(HttpClient client, Uri rpcUri,
        IReadOnlyCollection<ScannedUnit> units, string profile, IProgress<ExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (units.Count == 0 || string.IsNullOrWhiteSpace(profile))
            throw new ArgumentException("Select at least one unit and an active DCS profile.");
        var duplicate = units.GroupBy(u => (u.Category, u.Module, u.Type))
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate != null)
            throw new InvalidDataException($"Duplicate unit ID in the selected module: {duplicate.Key.Type}.");

        var version = await ReadIdentityAsync(client, rpcUri, profile, cancellationToken);

        var result = new List<ExtractedUnit>();
        foreach (var unit in units.OrderBy(u => u.Category, StringComparer.Ordinal)
                     .ThenBy(u => u.Module, StringComparer.Ordinal)
                     .ThenBy(u => u.Type, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new(result.Count, units.Count, unit.Type));
            var response = await ModScanner.CallAsync(client, rpcUri, BuildScript(unit), cancellationToken);
            if (response.ValueKind != JsonValueKind.Object ||
                !response.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("type", out var returnedType) || returnedType.ValueKind != JsonValueKind.String ||
                returnedType.GetString() != unit.Type ||
                !response.TryGetProperty("derived", out var derived) || derived.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) ||
                !response.TryGetProperty("sanitization", out var sanitization) || sanitization.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"DCS returned invalid extraction data for {unit.Type}.");
            foreach (var name in new[] { "unsupported", "cycles", "invalidNumbers", "invalidKeys" })
                if (!sanitization.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
                    !value.TryGetInt32(out var count) || count < 0)
                    throw new InvalidDataException($"DCS returned invalid sanitization diagnostics for {unit.Type}.");
            result.Add(new(unit, data.Clone(), derived.Clone(), sanitization.Clone()));
        }
        if (await ReadIdentityAsync(client, rpcUri, profile, cancellationToken) != version)
            throw new InvalidDataException("The connected DCS version changed during extraction; scan the units again.");
        progress?.Report(new(result.Count, units.Count, ""));
        return new(version, result);
    }

    private static async Task<string> ReadIdentityAsync(HttpClient client, Uri rpcUri, string profile,
        CancellationToken cancellationToken)
    {
        var identity = await ModScanner.CallAsync(client, rpcUri,
            "return { profile = lfs.writedir(), version = _APP_VERSION }", cancellationToken);
        if (identity.ValueKind != JsonValueKind.Object ||
            !identity.TryGetProperty("profile", out var returnedProfile) || returnedProfile.ValueKind != JsonValueKind.String ||
            !identity.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(version.GetString()) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(returnedProfile.GetString() ?? ""),
                Path.TrimEndingDirectorySeparator(profile), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The connected DCS profile or version changed; scan the units again.");
        return version.GetString()!;
    }

    internal static string BuildScript(ScannedUnit unit)
    {
        if (!ModScanner.Sources.TryGetValue(unit.Category, out var source))
            throw new ArgumentException("Unsupported unit category.", nameof(unit));
        var type = ModScanner.LuaString(unit.Type);
        var module = ModScanner.LuaString(unit.Module);
        var path = ModScanner.LuaString(unit.SourcePath);
        var aircraft = unit.Category is "planes" or "helicopters" ? "true" : "false";
        var liveries = unit.Category is "planes" or "helicopters" or "vehicles" ? "true" : "false";
        return $$"""
            local source = {{source}}
            if type(source) ~= "table" then error("Missing DCS unit category") end
            local wantedType, wantedOrigin, wantedPath = {{type}}, {{module}}, {{path}}
            local found
            for _, unit in pairs(source) do
                if type(unit) == "table" then
                    local origin = type(unit._origin) == "string" and unit._origin:find("%S") and unit._origin or ""
                    local file = type(unit._file) == "string" and unit._file or ""
                    if unit.type == wantedType and origin == wantedOrigin and file == wantedPath then
                        if found then error("Duplicate matching DCS units: " .. wantedType) end
                        found = unit
                    end
                end
            end
            if not found then error("Selected unit changed or is no longer loaded: " .. wantedType) end
            local stats = { unsupported = 0, cycles = 0, invalidNumbers = 0, invalidKeys = 0 }
            local nodes = 0
            local function clean(value, active, depth)
                local kind = type(value)
                if kind == "string" or kind == "boolean" then return value end
                if kind == "number" then
                    if value ~= value or value == math.huge or value == -math.huge then
                        stats.invalidNumbers = stats.invalidNumbers + 1
                        return nil
                    end
                    return value
                end
                if kind ~= "table" then
                    stats.unsupported = stats.unsupported + 1
                    return nil
                end
                if active[value] then
                    stats.cycles = stats.cycles + 1
                    return nil
                end
                nodes = nodes + 1
                if nodes > 100000 or depth > 64 then error("Unit data exceeds safe sanitization limits: " .. wantedType) end
                active[value] = true
                local result = {}
                for key, item in pairs(value) do
                    local keyType = type(key)
                    if keyType == "string" or (keyType == "number" and key == math.floor(key) and key ~= math.huge and key ~= -math.huge) then
                        local cleaned = clean(item, active, depth + 1)
                        if cleaned ~= nil then result[key] = cleaned end
                    else
                        stats.invalidKeys = stats.invalidKeys + 1
                    end
                end
                active[value] = nil
                return result
            end
            local data = clean(found, {}, 0)
            local derived = {}
            if {{liveries}} then
                local locale = string.lower(require("i18n").getLocale())
                if type(me_db.db.Countries) ~= "table" then error("DCS countries are unavailable") end
                local schemes, callsigns = {}, {}
                if {{aircraft}} then
                    local loadoutUtils = require("me_loadoututils")
                    loadoutUtils.initBriefingRoomPayloads(nil, nil, nil)
                    local payloads = loadoutUtils.getUnitPayloads(wantedType)
                    if type(payloads) ~= "table" then error("Payload presets unavailable for " .. wantedType) end
                    derived.payloadPresets = clean(payloads, {}, 0)
                end
                for _, country in pairs(me_db.db.Countries) do
                    if type(country) == "table" and type(country.ShortName) == "string" and country.ShortName ~= "" and country.WorldID ~= nil then
                        local countryId = tostring(country.WorldID)
                        local names = DCS.getObjectLiveriesNames(string.gsub(wantedType, "/", "_"), country.ShortName, locale)
                        if names and next(names) ~= nil then schemes[countryId] = clean(names, {}, 0) end
                        if {{aircraft}} then
                            local calls = me_db_api.db.getCallnames(country.WorldID, wantedType)
                            local unitByType = me_db_api.unit_by_type[wantedType]
                            if not calls and type(unitByType) == "table" and unitByType.attribute then
                                calls = me_db_api.db.getUnitCallnames(country.WorldID, unitByType.attribute)
                            end
                            if calls then callsigns[countryId] = clean(calls, {}, 0) end
                        end
                    end
                end
                derived.paintSchemes = schemes
                if {{aircraft}} then derived.callsigns = callsigns end
            end
            return { data = data, derived = derived, sanitization = stats }
            """;
    }
}
