namespace OdinBench;

internal sealed record Interval(long EndPresentNs, double DurationMs, double RelativeMs);
internal sealed record WindowStats(int WindowCount, double MedianFps, double? WindowMaxMs, double? LastP50Ms, double? LastP95Ms)
{
    public bool Approximate => true;
}
internal sealed record FrameDetails(int IntervalCount, double? Fps, double? MaxFrameMs, double? P99Ms, double? P99_9Ms,
    double? Low1Fps, double? Low0_1Fps, int Over50Ms, int Over100Ms, int Over200Ms, Interval[] LongestIntervals,
    WindowStats? Windows);

// Keep the largest ceil(N/divisor) values in a min-heap. The rest form a max-heap.
// Nearest rank is just outside the upper heap when N is an exact multiple of divisor.
internal sealed class UpperTail(int divisor)
{
    private readonly PriorityQueue<double, double> upper = new(), rest = new();
    private double sum;
    public int Count => upper.Count + rest.Count;
    public double Boundary => Count % divisor == 0 ? rest.Peek() : upper.Peek();
    public double Mean => sum / upper.Count;
    public double Median => (Boundary + upper.Peek()) / 2;

    public void Add(double value)
    {
        bool grow = Count % divisor == 0;
        if (grow) value = rest.EnqueueDequeue(value, -value);
        else if (value <= upper.Peek()) { rest.Enqueue(value, -value); return; }
        else
        {
            var displaced = upper.Dequeue();
            rest.Enqueue(displaced, -displaced);
            sum -= displaced;
        }
        upper.Enqueue(value, value);
        sum += value;
    }
}

internal sealed class FrameStatistics
{
    private readonly UpperTail one = new(100), tenth = new(1000), rates = new(2);
    private readonly List<Interval> longest = new(21);
    private long totalNs;
    private int over50, over100, over200;
    private double? windowMax;
    private GameNativeWindow? last;
    public int Count => one.Count;

    public void Add(GameNativeWindow window)
    {
        rates.Add(window.Fps);
        if (window.FrameTimeMaxMs is double max) windowMax = Math.Max(windowMax ?? max, max);
        last = window;
    }

    public void Add(long time, long duration, long first)
    {
        one.Add(duration);
        tenth.Add(duration);
        totalNs += duration;
        if (duration > 50_000_000) over50++;
        if (duration > 100_000_000) over100++;
        if (duration > 200_000_000) over200++;
        double ms = duration / 1e6;
        if (longest.Count == 20 && ms <= longest[^1].DurationMs) return;
        int index = longest.FindIndex(i => i.DurationMs < ms);
        longest.Insert(index < 0 ? longest.Count : index, new(time, ms, (time - first) / 1e6));
        if (longest.Count > 20) longest.RemoveAt(20);
    }

    // Independent of recording length: no scan/sort of prior frames on refresh or stop.
    public FrameDetails Snapshot() => new(Count, Count == 0 ? null : Count * 1e9 / totalNs,
        longest.FirstOrDefault()?.DurationMs, Count == 0 ? null : one.Boundary / 1e6,
        Count == 0 ? null : tenth.Boundary / 1e6, Count == 0 ? null : 1e9 / one.Mean,
        Count == 0 ? null : 1e9 / tenth.Mean, over50, over100, over200, longest.ToArray(),
        last == null ? null : new(rates.Count, rates.Median, windowMax, last.FrameTimeP50Ms, last.FrameTimeP95Ms));
}
