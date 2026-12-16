namespace OdinBench;

internal sealed record Pacing(double? ReportedFps, double? PresentedFps, double? Over50Percent,
    double? P95Ms, double[] IntervalsMs);

internal sealed class PacingWindow
{
    private const long WindowNs = 2_000_000_000;
    private readonly Queue<long> intervals = new();
    private long totalNs;

    public void Add(long durationNs)
    {
        intervals.Enqueue(durationNs);
        totalNs += durationNs;
        // Only complete presentation intervals, never device or host wall time.
        while (totalNs > WindowNs) totalNs -= intervals.Dequeue();
    }

    public Pacing Snapshot(double? reportedFps, bool advanced)
    {
        int count = intervals.Count;
        if (!advanced || count == 0) return new(reportedFps, null, null, null, []);
        double[] trace = intervals.Select(ns => ns / 1e6).ToArray();
        double p95 = trace.Order().ElementAt((int)Math.Ceiling(count * .95) - 1);
        return new(reportedFps, count * 1e9 / totalNs, 100d * trace.Count(ms => ms > 50) / count, p95, trace);
    }
}
