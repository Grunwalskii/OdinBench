namespace OdinBench;
internal sealed record StutterReport(string Game, int Intervals, int Over50, int Over100, int Over200, string Coverage, string DeepStatus, IReadOnlyList<StutterEvent> Events);
internal sealed record StutterEvent(double RelativeMs, double DurationMs, string Hint, string Evidence, string Timeline)
{
    public FrameWindow? Before { get; init; }
    public FrameWindow? During { get; init; }
    public FrameWindow? After { get; init; }
    public string? Headline { get; init; }
    public string? Explanation { get; init; }
}
internal sealed record FrameWindow(double? SpanMs, double? GameReadMiB, double? SystemReadMiB, double? GpuDeltaMiB,
    double? MemoryWaitMs, double? IoWaitMs, double? CpuPercent, double? GpuPercent, double? ThreadWaitMs,
    string? ThreadName, long? SwapInPages, long? MajorFaults);
internal sealed record DeepPoint(long DeviceUnixMs, int Pid, double DurationMs, long? ReadBytesDelta, IReadOnlyList<ThreadPoint> Threads, string Status);
internal sealed record ThreadPoint(int Tid, string Name, double? CpuMs, double? WaitMs, long? Switches, string? State);
