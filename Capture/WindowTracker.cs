using System.Text.Json;
using System.Text.RegularExpressions;

namespace OdinBench;

// A fresh-looking file can still belong to a stopped session. Require progress in this file.
internal sealed class WindowTracker
{
    private string? file;
    private long previous;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // Keep optional percentile fields independent from the validity of the FPS sample.
    private sealed record Metrics(long TimestampMs, JsonElement Fps, JsonElement FrameTimeMaxMs,
        JsonElement FrameTimeP50Ms, JsonElement FrameTimeP95Ms, JsonElement CpuUsagePercent, JsonElement GpuUsagePercent);

    public GameNativeWindow? Read(string? line, long? now, out double? cpu, out double? gpu)
    {
        cpu = gpu = null;
        string? priorFile = file;
        file = null;
        if (line == null || now == null) return null;
        var fields = line.Split(' ', 3);
        if (fields.Length != 3 || !Regex.IsMatch(fields[1], @"^[0-9]+$")) return null;
        Metrics? row;
        try { row = JsonSerializer.Deserialize<Metrics>(fields[2], Json); }
        catch (JsonException) { return null; }
        if (row == null || row.TimestampMs <= 0 || now - row.TimestampMs is < -500 or > 1500) return null;
        // System readings don't depend on frame delivery. Re-read duplicates only while fresh.
        static double? Percent(JsonElement value) => value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var n) && n is >= 0 and <= 100 ? n : null;
        if (row.TimestampMs <= now && row.TimestampMs >= previous)
        {
            cpu = Percent(row.CpuUsagePercent);
            gpu = Percent(row.GpuUsagePercent);
        }
        static double? Optional(JsonElement value) => value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out double ms) && ms > 0 && double.IsFinite(ms) ? ms : null;
        var max = Optional(row.FrameTimeMaxMs);
        if (Optional(row.Fps) is not double fps || (max == null && row.FrameTimeMaxMs.ValueKind is not
                (JsonValueKind.Undefined or JsonValueKind.Null))) return null;
        bool advancing = priorFile == fields[1] && row.TimestampMs > previous;
        file = fields[1];
        previous = Math.Max(previous, row.TimestampMs);
        return advancing ? new GameNativeWindow(row.TimestampMs, fps, max,
            Optional(row.FrameTimeP50Ms), Optional(row.FrameTimeP95Ms)) : null;
    }
}