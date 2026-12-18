using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Extractor;

public static class BriefingRoomProjection
{
    public static JsonObject Project(ExtractedUnit unit)
    {
        var data = JsonNode.Parse(unit.Data.GetRawText()) as JsonObject
            ?? throw new InvalidDataException($"Invalid raw data for {unit.Selection.Type}.");
        var derivedNode = JsonNode.Parse(unit.Derived.GetRawText());
        var derived = derivedNode as JsonObject;
        if (derived == null && derivedNode is JsonArray { Count: 0 }) derived = new JsonObject();
        if (derived == null) throw new InvalidDataException($"Invalid derived data for {unit.Selection.Type}.");

        var output = new JsonObject();
        Copy(output, "type", data, "type");
        Copy(output, "displayName", data, "DisplayName");
        if (unit.Selection.Module.Length > 0) output["module"] = unit.Selection.Module;
        if (output["type"] is not JsonValue type || !type.TryGetValue<string>(out var typeName) ||
            typeName != unit.Selection.Type || output["displayName"] is not JsonValue displayName ||
            !displayName.TryGetValue<string>(out var display) || string.IsNullOrWhiteSpace(display))
            throw new InvalidDataException($"Unit {unit.Selection.Type} has no type or display name.");

        switch (unit.Selection.Category)
        {
            case "planes":
            case "helicopters":
                CopyArray(output, "categories", data, "Categories");
                output["tasks"] = AsArray(Required(data, "Tasks", unit.Selection.Type), "Tasks");
                output["paintSchemes"] = AsMapOfArrays(Required(derived, "paintSchemes", unit.Selection.Type), "paintSchemes");
                output["callsigns"] = AsMapOfArrays(Required(derived, "callsigns", unit.Selection.Type), "callsigns");
                var payloads = AsArray(Required(derived, "payloadPresets", unit.Selection.Type), "payloadPresets");
                foreach (var payload in payloads)
                {
                    if (payload is not JsonObject preset)
                        throw new InvalidDataException($"Invalid payload preset for {unit.Selection.Type}.");
                    NormalizeArrayProperty(preset, "tasks");
                    NormalizeArrayProperty(preset, "pylons");
                }
                output["payloadPresets"] = payloads;
                Copy(output, "EPLRS", data, "EPLRS");
                Copy(output, "fuel", data, "M_fuel_max");
                Copy(output, "flares", data, "passivCounterm", "flare", "default");
                Copy(output, "chaff", data, "passivCounterm", "chaff", "default");
                if (Get(data, "AddPropAircraft") is { } extra)
                {
                    var props = new JsonArray();
                    foreach (var item in AsArray(extra, "AddPropAircraft"))
                    {
                        if (item is not JsonObject prop)
                            throw new InvalidDataException($"Invalid aircraft property for {unit.Selection.Type}.");
                        var selected = new JsonObject();
                        Copy(selected, "id", prop, "id");
                        Copy(selected, "defValue", prop, "defValue");
                        props.Add(selected);
                    }
                    output["extraProps"] = props;
                }
                if (Get(data, "panelRadio") is { } radios)
                {
                    var panel = AsArray(radios, "panelRadio");
                    foreach (var item in panel)
                    {
                        if (item is not JsonObject radio)
                            throw new InvalidDataException($"Invalid panel radio for {unit.Selection.Type}.");
                        NormalizeArrayProperty(radio, "channels");
                    }
                    output["panelRadio"] = panel;
                }
                var humanRadio = Required(data, "HumanRadio", unit.Selection.Type) as JsonObject
                    ?? throw new InvalidDataException($"Invalid radio for {unit.Selection.Type}.");
                var radioData = new JsonObject();
                Copy(radioData, "frequency", humanRadio, "frequency");
                Copy(radioData, "modulation", humanRadio, "modulation");
                if (radioData["frequency"] == null || radioData["modulation"] == null)
                    throw new InvalidDataException($"Incomplete radio for {unit.Selection.Type}.");
                output["radio"] = radioData;
                Copy(output, "ammoType", data, "ammo_type_default");
                Copy(output, "maxAlt", data, unit.Selection.Category == "planes" ? "H_max" : "H_stat_max");
                Copy(output, "cruiseSpeed", data, unit.Selection.Category == "planes" ? "V_opt" : "V_max_cruise");
                Copy(output, "shape", data, "Shape");
                Copy(output, "height", data, "height");
                Copy(output, "length", data, "length");
                Copy(output, "width", data, unit.Selection.Category == "planes" ? "wing_span" : "rotor_diameter");
                break;
            case "vehicles":
                Copy(output, "category", data, "category");
                output["paintSchemes"] = AsMapOfArrays(Required(derived, "paintSchemes", unit.Selection.Type), "paintSchemes");
                Copy(output, "shape", data, "visual", "shape");
                CopyRanges(output, data);
                break;
            case "ships":
                CopyArray(output, "categories", data, "Categories");
                Copy(output, "shape", data, "visual", "shape");
                Copy(output, "helicopterStorage", data, "Helicopter_Num_");
                Copy(output, "planeStorage", data, "Plane_Num_");
                CopyRanges(output, data);
                break;
            default:
                throw new ArgumentException("Unsupported unit category.", nameof(unit));
        }
        return output;
    }

    private static void CopyRanges(JsonObject output, JsonObject data)
    {
        Copy(output, "detectionRange", data, "DetectionRange");
        Copy(output, "threatRangeMin", data, "ThreatRangeMin");
        Copy(output, "threatRange", data, "ThreatRange");
    }

    private static JsonNode? Get(JsonNode? root, params string[] path)
    {
        foreach (var key in path)
        {
            if (root is not JsonObject obj || !obj.TryGetPropertyValue(key, out root)) return null;
        }
        return root;
    }

    private static JsonNode Required(JsonObject root, string key, string unit) =>
        Get(root, key) ?? throw new InvalidDataException($"Missing {key} for {unit}.");

    private static void Copy(JsonObject destination, string name, JsonObject root, params string[] path)
    {
        var value = Get(root, path);
        if (value != null) destination[name] = value.DeepClone();
    }

    private static void CopyArray(JsonObject destination, string name, JsonObject root, string source)
    {
        if (Get(root, source) is { } value) destination[name] = AsArray(value, source);
    }

    private static void NormalizeArrayProperty(JsonObject target, string name)
    {
        if (target[name] is { } value) target[name] = AsArray(value, name);
    }

    private static JsonArray AsArray(JsonNode value, string name)
    {
        if (value is JsonArray array) return (JsonArray)array.DeepClone();
        if (value is JsonObject obj)
        {
            var result = new JsonArray();
            foreach (var entry in obj.OrderBy(p => int.TryParse(p.Key, out var n) ? n : int.MaxValue)
                         .ThenBy(p => p.Key, StringComparer.Ordinal))
                result.Add(entry.Value?.DeepClone());
            return result;
        }
        throw new InvalidDataException($"Expected a Lua array for {name}.");
    }

    private static JsonObject AsMapOfArrays(JsonNode value, string name)
    {
        if (value is JsonArray { Count: 0 }) return new JsonObject();
        if (value is not JsonObject obj) throw new InvalidDataException($"Expected a Lua object for {name}.");
        var result = new JsonObject();
        foreach (var entry in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (entry.Value == null) throw new InvalidDataException($"Invalid {name} entry.");
            result[entry.Key] = AsArray(entry.Value, name);
        }
        return result;
    }
}
