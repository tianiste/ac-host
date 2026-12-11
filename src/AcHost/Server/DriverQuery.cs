using System.Net.Http;
using System.Text.Json;

namespace AcHost.Server;

/// <summary>A driver on the server. Name or car is null when the server didn't give one.</summary>
public sealed record ConnectedDriver(string? Name, string? CarId);

public sealed record DriverList(IReadOnlyList<ConnectedDriver> Drivers, int Slots);

/// <summary>Asks our own AssettoServer who is on it, through its entry list endpoint (see docs/decisions.md).</summary>
public static class DriverQuery
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    /// <returns>null when the server didn't give a usable answer: unknown, not "nobody".</returns>
    public static async Task<DriverList?> GetAsync(int httpPort, CancellationToken ct)
    {
        try
        {
            // "/JSON|<steam id>" is the entry list Content Manager reads; the id may be empty.
            var json = await Http.GetStringAsync($"http://127.0.0.1:{httpPort}/JSON|", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var drivers = new List<ConnectedDriver>();
            var slots = 0;
            foreach (var car in doc.RootElement.GetProperty("Cars").EnumerateArray())
            {
                slots++;
                if (car.GetProperty("IsConnected").GetBoolean())
                    drivers.Add(new ConnectedDriver(Text(car, "DriverName"), Text(car, "Model")));
            }
            return new DriverList(drivers, slots);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException
                                       or InvalidOperationException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static string? Text(JsonElement car, string key) =>
        car.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s
            ? s
            : null;
}
