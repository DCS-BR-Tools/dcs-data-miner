using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Extractor;

public static class OperatorCatalog
{
    private const string CoreResource = "Extractor.OperatorData.UnitOperators.json";
    private const string ModResource = "Extractor.OperatorData.UnitOperatorsMods.json";
    private static readonly Lazy<IReadOnlyDictionary<string, JsonObject>> Core = new(() => Load(CoreResource));
    private static readonly Lazy<IReadOnlyDictionary<string, JsonObject>> Mods = new(() => Load(ModResource));

    public static JsonObject? Find(string type, bool isMod)
    {
        var catalog = isMod ? Mods.Value : Core.Value;
        return catalog.TryGetValue(type, out var operators) ? (JsonObject)operators.DeepClone() : null;
    }

    private static IReadOnlyDictionary<string, JsonObject> Load(string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException($"Missing embedded operator catalog: {resourceName}.");
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"Invalid operator catalog: {resourceName}.");
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object ||
                !entry.TryGetProperty("type", out var typeValue) ||
                typeValue.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(typeValue.GetString()))
                throw new InvalidDataException($"Invalid unit identity in operator catalog: {resourceName}.");
            if (!entry.TryGetProperty("operators", out var operatorsValue) ||
                operatorsValue.ValueKind != JsonValueKind.Object ||
                operatorsValue.EnumerateObject().Any() == false)
                continue;

            var operators = new JsonObject();
            foreach (var country in operatorsValue.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(country.Name) ||
                    country.Value.ValueKind != JsonValueKind.Array ||
                    country.Value.GetArrayLength() != 2 ||
                    !country.Value[0].TryGetInt32(out var start) ||
                    !country.Value[1].TryGetInt32(out var end) || start > end)
                    throw new InvalidDataException($"Invalid operator period for {typeValue.GetString()} in {resourceName}.");
                operators[country.Name] = new JsonArray(start, end);
            }

            var type = typeValue.GetString()!;
            if (result.TryGetValue(type, out var existing))
            {
                if (!JsonNode.DeepEquals(existing, operators))
                    throw new InvalidDataException($"Conflicting operator records for {type} in {resourceName}.");
                continue;
            }
            result.Add(type, operators);
        }
        return result;
    }
}
