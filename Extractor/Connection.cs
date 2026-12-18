using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.IO;

namespace Extractor;

public record ConnectionResult(bool Connected, string Message);

public static class Connection
{
    private static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(7)
    };

    public static Task<ConnectionResult> CheckAsync(int port, bool gui) =>
        CheckAsync(Client, new Uri($"http://127.0.0.1:{port}/"), gui);

    public static Task<ConnectionResult> GetProfileAsync() =>
        GetProfileAsync(Client, new Uri("http://127.0.0.1:1234/"));

    internal static async Task<ConnectionResult> GetProfileAsync(HttpClient client, Uri baseUri)
    {
        try
        {
            using var response = await client.PostAsJsonAsync(new Uri(baseUri, "rpc?env=default"),
                new { jsonrpc = "2.0", method = "ping", @params = new[] { "return lfs.writedir()", "default" }, id = "profile" });
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("jsonrpc", out var protocol) || protocol.ValueKind != JsonValueKind.String ||
                protocol.GetString() != "2.0" ||
                !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() != "profile" ||
                root.TryGetProperty("error", out _) ||
                !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.String)
                return new(false, "The GUI endpoint did not return a valid DCS profile.");
            var path = result.GetString();
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
                return new(false, "The GUI endpoint returned an inaccessible or invalid DCS profile.");
            return new(true, Path.TrimEndingDirectorySeparator(path));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or ArgumentException)
        {
            return new(false, $"Could not determine the active profile: {ex.Message}");
        }
    }

    internal static async Task<ConnectionResult> CheckAsync(HttpClient client, Uri baseUri, bool gui)
    {
        try
        {
            using var health = await client.GetAsync(new Uri(baseUri, "health"));
            health.EnsureSuccessStatusCode();
            using var healthJson = JsonDocument.Parse(await health.Content.ReadAsStringAsync());
            if (healthJson.RootElement.ValueKind != JsonValueKind.Object ||
                !healthJson.RootElement.TryGetProperty("name", out var name) ||
                name.ValueKind != JsonValueKind.String || name.GetString() != "pelican" ||
                !healthJson.RootElement.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.String || status.GetString() != "OK")
                return new(false, "The endpoint did not identify itself as a healthy Pelican server.");

            var script = gui ? "return _APP_VERSION" : "return 'data-miner-connection-ok'";
            using var response = await client.PostAsJsonAsync(new Uri(baseUri, "rpc?env=default"),
                new { jsonrpc = "2.0", method = "ping", @params = new[] { script, "default" }, id = "1" });
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("jsonrpc", out var protocol) || protocol.ValueKind != JsonValueKind.String ||
                protocol.GetString() != "2.0" ||
                !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() != "1" ||
                root.TryGetProperty("error", out _) ||
                !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(result.GetString()) ||
                (!gui && result.GetString() != "data-miner-connection-ok"))
                return new(false, "Pelican responded, but the miner's Lua RPC check failed.");

            return new(true, gui ? $"Connected. DCS version: {result.GetString()}" : "Connected to the mission environment.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new(false, $"Connection check failed: {ex.Message}");
        }
    }
}
