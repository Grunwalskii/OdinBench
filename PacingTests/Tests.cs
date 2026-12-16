using System.Text.Json;
using OdinBench;

static Sample Ring(params long[] ms) => new("fixture.exe", "fixture", ms.Select(t => t * 1_000_000).ToArray(),
    null, null, null, null, null, null, null, null, null, null, null, null, null, 10_000, null);

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
    Console.WriteLine("PASS " + description);
}

static long[] Times(long start, params long[] durations)
{
    var result = new List<long> { start };
    foreach (var ms in durations) result.Add(result[^1] + ms);
    return result.ToArray();
}

var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"fixture-{Guid.NewGuid():N}"));
try
{
    using var run = new RunLog(root.FullName);
    var gn = run.Append(Ring() with { GameNative = new(9_900, 47.6, 42) });
    Check(gn.Pacing is { ReportedFps: 47.6, PresentedFps: null, IntervalsMs.Length: 0, Over50Percent: null, P95Ms: null },
        "GN-only: live pacing cannot invent presentations");
    run.Finish("fixture", false);
    var row = JsonSerializer.Deserialize<JsonElement>(File.ReadLines(Path.Combine(run.Folder, "samples.jsonl")).Single());
    Check(row.TryGetProperty("reportedFps", out var fps) && fps.GetDouble() == 47.6 &&
        row.GetProperty("gameNative").GetProperty("fps").GetDouble() == 47.6 && gn.Fps == 47.6,
        "GN-only: reported FPS logged alongside original fallback");

    using var vivid = new RunLog(root.FullName);
    vivid.Append(Ring(1, 2));
    long[] rhythm = [.. Enumerable.Repeat(new long[] { 25, 58, 25, 58, 25 }, 10).SelectMany(x => x), 25];
    rhythm[1] = 60;
    var times = Times(10, rhythm);
    var live = vivid.Append(Ring([2, .. times.Reverse(), 10, 0]) with { GameNative = new(9_800, 47.6, 40) });
    Check(live.Source == "SurfaceFlinger" && live.Details.Windows == null &&
        live.Pacing is { ReportedFps: 47.6, PresentedFps: double presented, P95Ms: 58, Over50Percent: double slow } trace &&
        Math.Round(presented, 2) == 26.33 && Math.Round(slow, 1) == 39.2 && trace.IntervalsMs.SequenceEqual(rhythm.Select(x => (double)x)),
        "Vivid-like mismatch: fresh GN 47.6 vs presented 26.33, chronological trace excluding baseline");

    Check(!vivid.Finish("fixture", false), "GN during SF does not mark the run incomplete");
    var saved = JsonSerializer.Deserialize<JsonElement>(File.ReadLines(Path.Combine(vivid.Folder, "samples.jsonl")).Last());
    Check(saved.TryGetProperty("presentedFps", out var measured) && measured.GetDouble() == live.Pacing!.PresentedFps &&
        saved.GetProperty("reportedFps").GetDouble() == 47.6 && saved.GetProperty("over50Percent").GetDouble() == live.Pacing.Over50Percent &&
        saved.GetProperty("gameNative").ValueKind == JsonValueKind.Null && !saved.TryGetProperty("intervalsMs", out _) &&
        !saved.TryGetProperty("pacing", out _) && row.GetProperty("presentedFps").ValueKind == JsonValueKind.Null &&
        row.GetProperty("over50Percent").ValueKind == JsonValueKind.Null, "JSONL: independent scalars only, no duplicate trace");

    using var sf = new RunLog(root.FullName);
    sf.Append(Ring(1));
    var steady = Enumerable.Repeat(new long[] { 33, 33, 34 }, 20).SelectMany(x => x).ToArray();
    var alternating = Enumerable.Repeat(new long[] { 16, 51, 16, 51, 15, 51 }, 10).SelectMany(x => x).ToArray();
    sf.Append(Ring([1, .. Times(100, steady[..30])]));
    var smooth = sf.Append(Ring(Times(1_100, steady[30..]))).Pacing;
    var rough = sf.Append(Ring(Times(2_100, alternating))).Pacing;
    Check(smooth is { ReportedFps: null, PresentedFps: 30, P95Ms: 34, Over50Percent: 0, IntervalsMs.Length: 60 } &&
        rough is { ReportedFps: null, PresentedFps: 30, P95Ms: 51, Over50Percent: 50 } &&
        rough.IntervalsMs.SequenceEqual(alternating.Select(x => (double)x)) && sf.Details.IntervalCount == 120,
        "SF-only: rolling two seconds across polls distinguish smooth vs uneven 30 FPS without truncating run");

    var gap = sf.Append(Ring(5_000, 5_050));
    Check(gap.Pacing is { PresentedFps: 20, IntervalsMs: [50], Over50Percent: 0 } && gap.Details.IntervalCount == 121,
        "Lost overlap: count only adjacent new frames, never join across gap; exactly 50 ms is not over");
    var missing = sf.Append(Ring());
    var baseline = sf.Append(Ring(6_000, 6_040));
    var recovered = sf.Append(Ring(6_040, 6_060, 6_080));
    Check(missing.Pacing is { PresentedFps: null, IntervalsMs.Length: 0 } && baseline.Pacing is { PresentedFps: null } &&
        recovered.Pacing is { PresentedFps: 50, IntervalsMs: [20] }, "Missing ring: hide pace, rebaseline then restart");

    var still = Ring(6_080) with { GameNative = new(9_900, 31, 63) };
    var fallback = sf.Append(still);
    var duplicate = sf.Append(still);
    Check(fallback is { Source: "GameNative", Fps: 31, Pacing: { ReportedFps: 31, PresentedFps: null, IntervalsMs.Length: 0 } } &&
        duplicate is { Source: "Sensors", Pacing: { ReportedFps: null, PresentedFps: null, Over50Percent: null } },
        "Stationary ring: hide frozen trace, retain fallback but never replay duplicate windows");

    var stalled = sf.Append(Ring(6_080, 9_080));
    Check(stalled is { Pacing: { PresentedFps: null, IntervalsMs.Length: 0 }, MaxFrameMs: 3000 } &&
        sf.Append(Ring(9_080, 9_105)).Pacing is { PresentedFps: 40, IntervalsMs: [25] },
        "Stall exceeding the live window belongs in full-run stutter stats, not live FPS");
    sf.Finish("fixture", false);
    var summary = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(sf.Folder, "summary.json")));
    Check(summary.GetProperty("maxFrameMs").GetDouble() == 3000 && summary.GetProperty("intervalCount").GetInt32() == 124 &&
        summary.GetProperty("gameNative").GetProperty("windowCount").GetInt32() == 1,
        "Reopened summary retains raw intervals and only actual fallback windows");

    using var restart = new RunLog(root.FullName);
    var tracker = new WindowTracker();
    GameNativeWindow? Metric(long stamp, long now) => tracker.Read(
        "@gn 1 " + JsonSerializer.Serialize(new { timestampMs = stamp, fps = 49 }), now, out _, out _);
    var start = restart.Append(Ring(2) with { GameNative = Metric(9_000, 10_000) });
    var fresh = restart.Append(Ring(2, 20, 45, 61) with { GameNative = Metric(9_500, 10_000) });
    var aged = restart.Append(Ring(61, 86) with { DeviceUnixMs = 12_000, GameNative = Metric(10_000, 12_000) });
    Check(start.Pacing is { PresentedFps: null, ReportedFps: null } &&
        fresh.Pacing is { ReportedFps: 49, IntervalsMs: [25, 16] } &&
        aged.Pacing is { ReportedFps: null, IntervalsMs: [25, 16, 25] },
        "New run: reset both clocks; stale GN cannot contaminate the independent SF trace");
}
finally { root.Delete(true); }
