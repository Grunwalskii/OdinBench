using System.Diagnostics;
using System.Text.Json;

namespace OdinBench;

internal readonly record struct MemoryStats(long? MaxSystemUsedKiB, long? MaxHudUsedKiB, long? MinAvailableKiB,
    long? MaxRssKiB, long? MaxVmSwapKiB, long? MaxGpuBytes, long? MaxZramUsedKiB, long? MaxZramPhysicalBytes)
{
    private static long? Max(long? a, long? b) => a == null || b > a ? b : a;

    public MemoryStats Include(Sample s) => new(
        Max(MaxSystemUsedKiB, s.SystemUsedKiB), Max(MaxHudUsedKiB, s.HudUsedKiB),
        MinAvailableKiB == null || s.AvailableKiB < MinAvailableKiB ? s.AvailableKiB : MinAvailableKiB,
        Max(MaxRssKiB, s.RssKiB), Max(MaxVmSwapKiB, s.VmSwapKiB), Max(MaxGpuBytes, s.GpuBytes),
        Max(MaxZramUsedKiB, s.ZramUsedKiB), Max(MaxZramPhysicalBytes, s.ZramPhysicalBytes));
}

internal readonly record struct LiveStats(int FrameCount, double? Fps, double? MaxFrameMs, string Source, MemoryStats Memory, FrameDetails Details)
{
    public Pacing? Pacing { get; init; }
}

internal sealed class RunLog : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly DateTimeOffset startedUtc = DateTimeOffset.UtcNow;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly StreamWriter writer;
    private readonly FrameStatistics stats = new();
    private PacingWindow pacing = new();
    private long windowTimestamp;
    private MemoryStats memory;
    private readonly Usage cpu = new(), gpu = new();

    private sealed class Usage
    {
        private double sum;
        private int count;
        public double? Average => count == 0 ? null : sum / count;
        public double? Peak { get; private set; }

        public void Add(double? value)
        {
            if (value is not (>= 0 and <= 100)) return;
            count++;
            sum += value.Value;
            Peak = Math.Max(Peak ?? 0, value.Value);
        }
    }

    private string? game;
    private long watermark, previous, first;
    private int frames, gapCount;
    private bool missingRing, stationary;

    public string Folder { get; }
    public FrameDetails Details => stats.Snapshot();
    public Upscaling Scaling { get; private set; } = new();
    public string? DisplayResolution { get; private set; }
    public int FrameCount => frames;
    private long? firstDeviceMs;

    private readonly ContainerExport? containerExport;

    public RunLog(string root, ContainerExport? containerExport = null)
    {
        this.containerExport = containerExport;
        Folder = Path.Combine(root, $"{startedUtc:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Folder);
        writer = new StreamWriter(new FileStream(Path.Combine(Folder, "samples.jsonl"),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
    }

    public LiveStats Append(Sample sample, NeuralScale? reading = null, ContainerSnapshot? snapshot = null)
    {
        var elapsed = clock.Elapsed.TotalMilliseconds;
        firstDeviceMs ??= sample.DeviceUnixMs;
        DisplayResolution ??= sample.DisplayResolution;
        Scaling = (reading ?? NeuralScale.Missing).At(firstDeviceMs, sample.DeviceUnixMs).WithSelection(snapshot);
        bool baseline = watermark == 0;
        game ??= sample.Game;
        memory = memory.Include(sample);
        cpu.Add(sample.CpuUsagePercent);
        gpu.Add(sample.GpuUsagePercent);
        var ring = sample.PresentNs.Where(t => t > 0 && t < long.MaxValue).Distinct().Order().ToArray();
        var fresh = baseline ? Array.Empty<long>() : ring.Where(t => t > watermark).ToArray();
        var window = sample.GameNative;
        if (window != null)
        {
            if (window.TimestampMs <= windowTimestamp) window = null;
            else windowTimestamp = window.TimestampMs;
        }
        missingRing |= ring.Length == 0;
        stationary = !baseline && ring.Length != 0 && fresh.Length == 0;
        bool surface = ring.Length != 0 && !stationary;
        var reportedFps = window?.Fps;
        if (surface) window = null;
        if (window != null) stats.Add(window);
        string source = window != null ? "GameNative" : surface ? "SurfaceFlinger" : "Sensors";
        var row = JsonSerializer.SerializeToNode(sample with { PresentNs = fresh, GameNative = window }, Json)!;
        row["upscaling"] = JsonSerializer.SerializeToNode(Scaling, Json);
        row["source"] = source;
        row["reportedFps"] = reportedFps;
        row["hostElapsedMs"] = elapsed;
        row["baseline"] = baseline;
        // Only adjacent snapshots sharing the previous high-water mark prove continuity.
        bool gap = watermark != 0 && !ring.Contains(watermark);
        row["gap"] = gap;

        watermark = ring.Length == 0 ? 0 : Math.Max(watermark, ring[^1]);
        if (gap)
        {
            previous = 0;
            pacing = new();
            gapCount++;
        }
        int before = stats.Count;
        foreach (long time in fresh)
        {
            if (first == 0) first = time;
            if (previous != 0)
            {
                long duration = time - previous;
                stats.Add(time, duration, first);
                pacing.Add(duration);
            }
            previous = time;
            frames++;
        }
        bool advanced = stats.Count != before;
        var current = pacing.Snapshot(reportedFps, advanced);
        row["presentedFps"] = current.PresentedFps;
        row["over50Percent"] = current.Over50Percent;
        writer.WriteLine(row.ToJsonString());

        var d = Details;
        LiveStats live = advanced
            ? new(frames, d.Fps, d.MaxFrameMs, source, memory, d)
            : new(frames, window?.Fps, window?.FrameTimeMaxMs, source, memory, d);
        return live with { Pacing = current };
    }

    public bool Finish(string endReason, bool failed, ContainerSnapshot? activeContainer = null)
    {
        writer.Dispose();
        var d = Details;
        int n = d.IntervalCount;
        var gameNative = d.Windows;
        bool surfaceFlingerIncomplete = missingRing || stationary || gapCount != 0 || n == 0 || gameNative != null;
        bool incomplete = failed || surfaceFlingerIncomplete;
        var summary = new
        {
            game, activeContainer, containerExport, startedUtc, endedUtc = DateTimeOffset.UtcNow, endReason, incomplete, gapCount,
            surfaceFlingerIncomplete, gameNative, memory, DisplayResolution,
            upscaling = Scaling.WithSelection(activeContainer),
            avgCpuUsagePercent = cpu.Average, maxCpuUsagePercent = cpu.Peak,
            avgGpuUsagePercent = gpu.Average, maxGpuUsagePercent = gpu.Peak,
            frameCount = frames, d.IntervalCount, d.Fps, smallSample = n < 1000,
            d.P99Ms, d.P99_9Ms, d.MaxFrameMs, d.Low1Fps, d.Low0_1Fps,
            d.Over50Ms, d.Over100Ms, d.Over200Ms, d.LongestIntervals
        };
        using var output = new FileStream(Path.Combine(Folder, "summary.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(output, summary, new JsonSerializerOptions(Json) { WriteIndented = true });
        return incomplete;
    }

    public void Dispose() => writer.Dispose();
}