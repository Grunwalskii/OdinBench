using OdinBench;

internal static class SnapshotTests
{
    public static async Task RunAsync()
    {
        Environment.SetEnvironmentVariable("ODIN_FAKE", "snapshot");
        var started = DateTimeOffset.UtcNow;
        SnapshotReading reading = await CaptureSession.TakeSnapshotAsync(CancellationToken.None);
        if (reading.Serial != "SECRET-1" || reading.Game != "bg3_dx11.exe (PID 6485)" || reading.Layer != "gndrm-scanout#2835"
            || reading.StartedUtc < started || reading.StartedUtc > DateTimeOffset.UtcNow || reading.StartedUtc.Offset != TimeSpan.Zero
            || reading.WindowMs != 1000 || reading.Frames != 25 || reading.Fps != 25 || reading.CpuPercent != 25 || reading.GpuPercent != 45)
            throw new Exception($"Snapshot: wrong window, identity or load: {reading}");
        foreach (var mode in new[] { "frozen", "reset", "overflow", "short", "stale", "zero", "unordered", "badRow", "pendingHole", "truncated", "delayed" })
            await Reject(mode, "FPS");
        foreach (var mode in new[] { "twoParents", "twoChildren", "reparented", "lostParent" }) await Reject(mode, "Layer");
        foreach (var mode in new[] { "tiedGame", "changedPid", "reusedPid", "zombie", "lostProcess" }) await Reject(mode, "Spiel");
        Environment.SetEnvironmentVariable("ODIN_FAKE", "partial");
        var partial = await CaptureSession.TakeSnapshotAsync(CancellationToken.None);
        if (partial is not { CpuPercent: null, GpuPercent: null, Frames: 25, Layer: "SurfaceView[app.gamenative/app.gamenative.MainActivityAliasDefault](BLAST)#2833" })
            throw new Exception($"Snapshot: missing sensors or parent-only layer: {partial}");
        foreach (var mode in new[] { "multiple", "unsafe" }) await Reject(mode, "Gerät");
        Environment.SetEnvironmentVariable("ODIN_FAKE", "timeout");
        using var cancel = new CancellationTokenSource(300);
        try { await CaptureSession.TakeSnapshotAsync(cancel.Token); throw new Exception("Snapshot did not cancel"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Console.WriteLine("PASS: manual snapshot, coverage, identity, usage, cancellation");
    }

    static async Task Reject(string mode, string expected)
    {
        Environment.SetEnvironmentVariable("ODIN_FAKE", mode);
        try { await CaptureSession.TakeSnapshotAsync(CancellationToken.None); }
        catch (InvalidOperationException e) when (e.Message.Contains(expected) && !e.Message.Contains("SECRET-1")) { return; }
        throw new Exception($"Snapshot accepted {mode}");
    }

    public static int Respond(string? mode, string probe, Func<string?, int, string> layers, Func<string,string> readThrough)
    {
        if (!probe.Contains("ps -A -o PID,RSS,NAME") || !probe.Contains("dumpsys SurfaceFlinger --list")) return 2;
        const string game = "6485 25000 bg3_dx11.exe.exe\n5555 50000 winhandler.exe";
        Console.WriteLine(game);
        if (mode == "tiedGame") Console.WriteLine("6800 25000 other.exe");
        bool parentOnly = mode == "partial";
        Console.WriteLine(layers(parentOnly ? "foreign" : mode, 0));
        Console.WriteLine("@ready");
        var script = readThrough("echo @end");
        string[] required = ["pid=6485", parentOnly ? "surface='SurfaceView[app.gamenative/app.gamenative.MainActivityAliasDefault](BLAST)#2833'" : "surface='gndrm-scanout#2835'", "dumpsys SurfaceFlinger --list", "ps -A -o PID,RSS,NAME",
            "/proc/$pid/stat", "/proc/stat", "/sys/class/kgsl/kgsl-3d0/gpu_busy_percentage", "for offset in 10 20 30 40 50 60 70 80 90 100", "remaining=$((start + offset - now))", "sleep \"0.", "echo @end"];
        string[] forbidden = ["--latency-clear", "while :", "sleep 0.1", "metrics-", "thermalservice", "evil", "#990", "run-as", "su "];
        if (required.Any(c => !script.Contains(c)) || forbidden.Any(c => (probe + script).Contains(c))
            || script.Split("dumpsys SurfaceFlinger --latency \"$surface\"").Length != 3) return 3;
        const string proc = "6485 (bg3 ) dx11) S 4 5 6 7 8 9 10 11 123 13 14 15 16 17 18 19 20 21 222";
        Console.WriteLine(proc);
        Console.WriteLine("@before\n8333333");
        // Old activity at a different rate; suspend offset makes uptime unsuitable as a presentation timestamp.
        for (int n = -50; n <= 0; n++) Console.WriteLine($"1 {10000000000L + n * 10000000L} 2");
        Console.WriteLine("1 9223372036854775807 2\n@usage\n@elapsed 870.50\n@cpuStat cpu 10 0 0 10 0 0 0 0 0 0");
        for (int i = 0; i < 10; i++) Console.WriteLine(mode == "partial" && i > 0 ? "@gpuBusy 105 %" : $"@gpuBusy {10*i} %");
        if (mode != "partial") Console.WriteLine("@cpuStat cpu 30 0 5 80 5 0 0 0 0 0");
        Console.WriteLine(mode == "delayed" ? "@elapsed 873.00" : "@elapsed 871.52");
        if (mode == "truncated") { Console.WriteLine("@end"); return 0; }
        Console.WriteLine("@after\n8333333\n0 0 0");
        if (mode is not ("overflow" or "reset" or "zero"))
            for (int n = -50; n <= 0; n++) Console.WriteLine($"1 {10000000000L + n * 10000000L} 2");
        int frames = mode switch { "frozen" or "zero" => 0, "short" => 24, "stale" => 64, _ => 26 };
        for (int n = 1; n <= frames; n++)
        {
            if (n == 3) Console.WriteLine(mode switch {
                "pendingHole" => "1 9223372036854775807 2", "badRow" => "1 bad 2", "unordered" => "1 10000000001 2",
                _ => "1 10080000000 2" }); // repeated actual presentations count once
            Console.WriteLine($"1 {(mode == "reset" ? 0 : 10000000000L) + n * 40000000L} 2");
        }
        Console.WriteLine("1 9223372036854775807 2\n@identity");
        if (mode != "lostProcess") Console.WriteLine(mode switch {
            "reusedPid" => proc.Replace("222", "223"), "zombie" => proc.Replace(") S", ") Z"), _ => proc });
        Console.WriteLine(mode == "changedPid" ? game.Replace("6485", "6486") : game);
        if (mode != "lostParent") Console.WriteLine(layers(parentOnly ? "foreign" : mode, mode == "reparented" ? 2 : 1));
        Console.WriteLine("@end");
        return 0;
    }
}