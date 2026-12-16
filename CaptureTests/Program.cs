using OdinBench;

// The test apphost doubles as a standalone offline adb.exe for GUI integration.
if (args.Length != 0) return Fake(args);
var dir = AppContext.BaseDirectory;
if (!File.Exists(Path.Combine(dir, "adb.exe"))) throw new Exception("Fake adb.exe fehlt");
Environment.SetEnvironmentVariable("PATH", dir);
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
await SnapshotTests.RunAsync();
Environment.SetEnvironmentVariable("ODIN_FAKE", "test");
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var samples = new List<Sample>();
var identified = new List<(string Serial, string Name)>();
await CaptureSession.RunAsync(s => { samples.Add(s); if (samples.Count == 2) stop.Cancel(); }, stop.Token,
    (serial, exe) => identified.Add((serial, exe)));
Check(identified.SequenceEqual([("SECRET-1", "DaysGone.exe")]), "Identify serial and basename once, before sampling");
Check(samples.Count == 2, "ordered callbacks and normal cancellation");
var json = System.Text.Json.JsonSerializer.SerializeToElement(samples[1]);
foreach (var key in new[] { "CpuMHz", "GpuMHz", "CpuTempC", "GpuTempC", "SkinTempC", "ContainerInfo" })
    Check(json.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Null, $"null {key} serialized");
Check(samples[0].Game == "DaysGone.exe (PID 456)" && samples[1].Layer == Layer(), "game and layer");
Check(samples[0].PresentNs.SequenceEqual(new long[]{10,20,20}) && samples[1].PresentNs.SequenceEqual(new long[]{20,30}), "raw actual presents");
Check(samples[0] == new Sample(samples[0].Game, Layer(), samples[0].PresentNs, 111,222,333,444,555,123,777,456,1001,999,0,666,789,1700000000123,1)
    { CpuMHz = 3200.5, GpuMHz = 680.25, CpuTempC = 63.8, GpuTempC = 52.9, SkinTempC = 42.375 }, "snapshot counters and MHz conversions");
Check(samples[1] == new Sample(samples[1].Game, Layer(), samples[1].PresentNs, null,null,null,null,null,null,null,null,null,null,null,null,null,null,1), "unavailable is not zero");
var scan = await CapturePair("scanout", 4);
static string? Display(Sample s) => System.Text.Json.JsonSerializer.SerializeToElement(s)
    .TryGetProperty("DisplayResolution", out var value) ? value.GetString() : null;
Check(scan.All(s => Display(s) == "1920x1080") && Display(samples[0]) == null,
    "Use the initial override for display 0 only, never the base panel or another display");
Check(scan[0].Layer == "gndrm-scanout#2835" && scan[0].PresentNs.SequenceEqual([1000000000L, 1033280000L])
    && scan[1].PresentNs.Last() == 1066560000L, "BG3: query direct scanout, not zero-only BLAST parent");
Check(scan[2].PresentNs.Length == 0 && scan[3].Layer == "gndrm-scanout#2835" && scan[3].PresentNs.Length == 2,
    "Revalidate parent each sample, discard reparented ring, recover");
static bool Usage(Sample sample, double? cpu, double? gpu)
{
    var data = System.Text.Json.JsonSerializer.SerializeToElement(sample);
    bool Match(string key, double? expected) => data.TryGetProperty(key, out var value)
        && (expected == null ? value.ValueKind == System.Text.Json.JsonValueKind.Null : value.GetDouble() == expected);
    return Match("CpuUsagePercent", cpu) && Match("GpuUsagePercent", gpu);
}
Check(scan[1].GameNative?.Fps == 28.9 && Usage(scan[1], 44, 99) && Usage(scan[2], 44, 99)
    && scan[2].GameNative == null && Usage(scan[3], null, null), "Usage independent of SF, fresh duplicates only");
var load = await CapturePair("load", 5);
Check(Usage(load[0], null, 99) && Usage(load[1], 25, 0) && Usage(load[2], 0, 100)
    && Usage(load[3], null, null) && Usage(load[4], null, null), "System deltas, KGSL, zero, invalid, unavailable");
foreach (var mode in new[] { "foreign", "twoChildren", "twoParents" })
{
    var pair = await CapturePair(mode);
    Check(pair.All(s => !s.Layer.StartsWith("gndrm-") && s.PresentNs.Length == 0), "No unsafe scanout: " + mode);
}
var bg = await CapturePair("bg3");
foreach (var sample in bg)
{
    Check(sample.CpuCoreMHz is [1804.8, 1804.8, 1804.8, 1804.8, 1804.8, 1804.8, 3200.5, 3200.5]
        && sample.CpuMHz == 3200.5, "BG3: shared policy clocks by CPU ID and aggregate maximum");
}
static bool HasWindow(Sample s) => s.GameNative is { Fps: 31.05, FrameTimeMaxMs: 49.60 };
Check(bg.All(s => s.Game == "bg3_dx11.exe (PID 22621)" && s.PresentNs.Length == 0 && s.ThermalStatus == 5)
    && !HasWindow(bg[0]) && HasWindow(bg[1]), "BG3 zero ring: fresh advancing window only, thermal 5");
Check(bg[1].GameNative is { FrameTimeP50Ms: 33.27, FrameTimeP95Ms: 33.57 },
    "Retain native BG3 P50/P95");
var sparse = await CapturePair("sparse");
Check(sparse[0].CpuCoreMHz is [1500, 1500, 1500, 1500, 1500, 1500, 2800, 2800], "Initial full set");
Check(sparse[1].CpuCoreMHz is [null, 900, null, null, null, 900, null, 2700] && sparse[1].CpuMHz == 3100,
    "Offline, zero or invalid clocks leave gaps; membership-free kHz still contributes to max");
Check(samples.All(s => s.CpuCoreMHz == null), "No inferred IDs from legacy or missing data");
var unusual = await CapturePair("optional");
Check(unusual[1].GameNative is { Fps: 29, FrameTimeP50Ms: null, FrameTimeP95Ms: null }, "Bad optional values must not erase valid window FPS");
var missing = await CapturePair("sensors");
Check(missing.All(s => s.GameNative == null && s.ThermalStatus == 5 && s.CpuMHz > 0), "Sensors-only mode");
var edge = await CapturePair("edge", 11);
Check(edge.Select(s => s.GameNative != null).SequenceEqual(new[] { false, true, false, false, false, false, false, false, false, false, true }),
    "Duplicate, partial, denied, stale, future, invalid, rotation and recovery");
var memory = System.Text.Json.JsonSerializer.SerializeToElement(bg[1]);
foreach (var (key, value) in new Dictionary<string, long> {
    ["MemTotalKiB"] = 16777216, ["MemFreeKiB"] = 2097152, ["CachedKiB"] = 4194304, ["ShmemKiB"] = 262144,
    ["SystemUsedKiB"] = 14680064, ["HudUsedKiB"] = 10485760, ["AvailableKiB"] = 5242880,
    ["RssKiB"] = 6291456, ["VmSwapKiB"] = 524288, ["GpuBytes"] = 3221225472,
    ["ZramUsedKiB"] = 2097152, ["ZramTotalKiB"] = 8388608, ["ZramPhysicalBytes"] = 1073741824 })
    Check(memory.TryGetProperty(key, out var actual) && actual.GetInt64() == value, "BG3 memory: " + key);
var invalid = await CapturePair("invalidMemory");
foreach (var s in invalid)
{
    var data = System.Text.Json.JsonSerializer.SerializeToElement(s);
    foreach (var key in new[] { "SystemUsedKiB", "HudUsedKiB", "ShmemKiB", "ZramUsedKiB", "ZramTotalKiB", "ZramPhysicalBytes" })
        Check(data.GetProperty(key).ValueKind == System.Text.Json.JsonValueKind.Null, "Unavailable or invalid: " + key);
}
Check(invalid[1].SwapTotalKiB == 0, "Swap disabled");
var hot = await CapturePair("hot");
Check(hot.All(s => s is { ThermalStatus: 3, CpuTempC: 63.8, GpuTempC: 52.9, SkinTempC: 42.375 }), "Hot start keeps recording current sensors");
var critical = await CapturePair("critical");
Check(critical[0].ThermalStatus == 1 && critical[1] is { ThermalStatus: 4, SkinTempC: 61.179 }, "Critical refresh reaches the recorder");
await Failure("replace", "Layer", 1);
await Failure("exit", "Spiel", 1);
await Failure("restart", "Spiel", 1);
foreach (var mode in new[] { "empty", "ambiguous", "absent" })
{
    var pair = await CapturePair(mode);
    Check(pair.All(s => s.PresentNs.Length == 0 && s.CpuMHz == 3200.5), mode + ": sensors without FPS");
}
await Failure("disconnect", "USB", 1);
await Failure("multiple", "Gerät");
await Failure("unauthorized", "USB");
await Failure("unsafe", "Gerät");
await Failure("nogame", "Spiel");
await Failure("failedscan", "USB");
Environment.SetEnvironmentVariable("ODIN_FAKE", null);
using var liveStop = new CancellationTokenSource(5000);
var live = new List<Sample>();
await CaptureSession.RunAsync(s => { live.Add(s); if (live.Count == 6) liveStop.CancelAfter(100); }, liveStop.Token);
Check(live.Count == 6 && live[1].PresentNs.Except(live[0].PresentNs).Count() == 30, "offline UI stream");
Check(live[1].DeviceUnixMs - live[0].DeviceUnixMs == 500, "offline elapsed time");
Check(live.All(s => s.CpuMHz == 3200.5 && s.GpuMHz == 680.25), "offline live clocks");
Check(live.Take(5).All(s => s.CpuTempC == 63.8 && s.GpuTempC == 52.9 && s.SkinTempC == 42.375), "initial HAL temperatures persist until refresh");
Check(live[5] is { CpuTempC: 62.7, GpuTempC: 51.6, SkinTempC: 41.1 }, "refresh HAL readings");
await Failure("timeout", "Zeitüberschreitung");
Console.WriteLine("PASS: capture, scanout, utilization, BG3 zero ring, per-core policy clocks, sensors, window validation, RAM/ZRAM, thermal, continuity, selection, timeout");
return 0;

static async Task<List<Sample>> CapturePair(string mode, int count = 2)
{
    Environment.SetEnvironmentVariable("ODIN_FAKE", mode);
    using var watchdog = new CancellationTokenSource(10000);
    var pair = new List<Sample>();
    await CaptureSession.RunAsync(s => { pair.Add(s); if (pair.Count == count) watchdog.Cancel(); }, watchdog.Token);
    Check(pair.Count == count, $"{mode}: expected {count} samples before cancellation");
    return pair;
}

static async Task Failure(string mode, string expected, int count=0)
{
    Environment.SetEnvironmentVariable("ODIN_FAKE", mode);
    using var watchdog = new CancellationTokenSource(10000);
    int seen = 0;
    try { await CaptureSession.RunAsync(s => { if (++seen > count) watchdog.Cancel(); }, watchdog.Token); }
    catch (InvalidOperationException ex) when (ex.Message.Contains(expected) && !ex.Message.Contains("SECRET-1"))
    {
        Check(seen == count, $"{mode}: got {seen} samples");
        return;
    }
    throw new Exception($"Expected {expected}: {mode}");
}

static void Check(bool ok, string name) { if (!ok) throw new Exception(name); }
static string Layer() => "SurfaceView[app.gamenative/app.gamenative.MainActivityAliasDefault](BLAST)#2000";
static string AndroidLayers(string? mode, int i) => """
    RequestedLayerState{gndrm-cursor#2836 parentId=2833}
    RequestedLayerState{SurfaceView[app.gamenative/app.gamenative.MainActivityAliasDefault](BLAST)#2833 parentId=2832}
    RequestedLayerState{gndrm-scanout#2835BackgroundColorLayer#2147483688 parentId=2835 !handle z=-2147483648}
    RequestedLayerState{gndrm-scanout#2837;evil parentId=2833}
    RequestedLayerState{gndrm-scanout#2838 parentId=28330}
    RequestedLayerState{SurfaceView[other/app](BLAST)#999 parentId=998}
    RequestedLayerState{gndrm-scanout#990 parentId=999}
    """ + (mode == "foreign" ? "" : i == 2 ? "\nRequestedLayerState{gndrm-scanout#2835 parentId=999}"
        : "\nRequestedLayerState{gndrm-scanout#2835 parentId=2833}")
    + (mode == "twoChildren" ? "\nRequestedLayerState{gndrm-scanout#2839 parentId=2833}" : "")
    + (mode == "twoParents" ? "\n" + Layer() : "");
static int Fake(string[] args)
{
    var mode = Environment.GetEnvironmentVariable("ODIN_FAKE");
    if (args is ["devices"])
    {
        Console.WriteLine("List of devices attached");
        Console.WriteLine(mode switch {
            "multiple" => "SECRET-1\tdevice\r\nSECRET-2\toffline",
            "unauthorized" => "SECRET-1\tunauthorized",
            "unsafe" => "SECRET-1;echo\tdevice",
            _ => "SECRET-1\tdevice" });
        return mode == "failedscan" ? 1 : 0;
    }
    if (args is not ["-s", "SECRET-1", "shell", "-T", "sh"]) return 1;
    if (mode == "timeout") Thread.Sleep(15000);
    var probe = ReadThrough("echo @ready");
    if (probe.Contains("echo @snapshot")) return SnapshotTests.Respond(mode, probe, AndroidLayers, ReadThrough);
    if (!probe.Contains("dumpsys thermalservice" + Environment.NewLine)) return 2;
    if (!probe.Contains("ps -A -o PID,RSS,NAME") || !probe.Contains("SurfaceFlinger --list")) return 2;
    if (mode == "nogame") { Console.WriteLine("123 9999 start.exe.exe\n123 80 winhandler.exe\n@ready"); return 0; }
    bool android = mode is "scanout" or "foreign" or "twoChildren" or "twoParents";
    bool demo = mode is "bg3" or "sensors" || android;
    if (demo) Console.WriteLine("22621 99999 bg3_dx11.exe");
    Console.WriteLine("    mBaseDisplayInfo=DisplayInfo{displayId 0, real 1080 x 1920,");
    Console.WriteLine("    mOverrideDisplayInfo=DisplayInfo{displayId 1, real 800 x 600,");
    if (mode == "scanout" && probe.Split("dumpsys display | grep").Length == 2)
        Console.WriteLine("    mOverrideDisplayInfo=DisplayInfo{\"Built-in Screen\", displayId 0, displayGroupId 0, FLAG_SECURE, FLAG_SUPPORTS_PROTECTED_BUFFERS, FLAG_TRUSTED, real 1920 x 1080, ");
    if (mode == "ambiguous") Console.WriteLine(Layer().Replace("#2000", "#1998"));
    Console.WriteLine($$"""
        Thermal Status: {{(demo ? 5 : mode == "hot" ? 3 : 1)}}
        Cached temperatures:
        Temperature{mValue=93.5, mType=0, mName=CPU7, mStatus=0}
        Current temperatures from HAL:
          Temperature{mValue=63.8, mType=0, mName=CPU7, mStatus=0}
          Temperature{mValue=58.6, mType=0, mName=CPU1, mStatus=0}
          Temperature{mValue=50.4, mType=1, mName=GPU0, mStatus=0}
          Temperature{mValue=52.9, mType=1, mName=GPU1, mStatus=0}
          Temperature{mValue=42.375, mType=3, mName=skin, mStatus=0}
          Temperature{mValue=41.2, mType=3, mName=skin2, mStatus=0}
          Temperature{mValue=84.6, mType=2, mName=battery, mStatus=0}
        Temperature static thresholds from HAL:
          Temperature{mValue=96.4, mType=3, mName=skin, mStatus=0}
        PID RSS NAME
        111 9000 C:\Windows\start.exe
        123 8000 winhandler.exe
        124 7800 crs-handler.exe
        234 500 launcher.exe
        456 7000 A:\Days Gone\BendGame\Binaries\Win64\DaysGone.exe.exe
        SurfaceView[unrelated](BLAST)#3000
        app.gamenative/app.gamenative.MainActivityAliasDefault#1
        {{(android ? AndroidLayers(mode, -1) : mode == "absent" ? "" : "RequestedLayerState{" + Layer() + " parentId=2370}")}}
        @ready
        """);
    var loop = ReadThrough("done");
    string[] commands = ["--latency ", demo ? "pid=22621" : "pid=456", "/proc/$pid/stat", "/proc/$pid/status",
        "MemTotal|MemFree|Cached|Shmem", "/proc/swaps", "/sys/block/zram0/mm_stat", "/proc/meminfo", "/proc/vmstat", "/proc/diskstats", "/proc/pressure/memory", "/proc/pressure/io",
        "/sys/class/kgsl/kgsl/proc/$pid/kernel", "dumpsys thermalservice" + Environment.NewLine,
        "echo @thermal", "echo @cpuKhz", "echo @gpuHz", "read -r stat < /proc/stat",
        "read -r busy < /sys/class/kgsl/kgsl-3d0/gpu_busy_percentage",
        "/sys/devices/system/cpu/cpufreq/policy*", "read -r khz < \"$policy/scaling_cur_freq\"",
        "read -r cpus < \"$policy/affected_cpus\"", "/sys/class/kgsl/kgsl-3d0/gpuclk", "date +%s%N", "echo @end"];
    if (!loop.Contains("tail -c 4096 \"$dir/metrics-$id.jsonl\"") || !loop.Contains("*[!0-9]*")
        || !loop.Contains("--latency \"$surface\"") || !loop.Contains("SurfaceView\\[app\\.gamenative/")) return 3;
    if (loop.Contains("dumpsys display") || commands.Any(c => !loop.Contains(c)) || loop.Contains("--latency-clear") || loop.Split("--latency ").Length != 2
        || loop.Contains("evil") || loop.Contains("#990")) return 3;
    bool child = loop.Contains("surface='gndrm-scanout#2835'");
    if (android && mode != "scanout" && child) return 3;
    for (int i=0;;i++)
    {
        if (mode == "critical" && i == 1)
            Console.WriteLine("""
                @thermal
                Thermal Status: 4
                Current temperatures from HAL:
                Temperature{mValue=61.179, mType=3, mName=skin, mStatus=5}
                """);
        if (mode == "test" && i == 1)
            Console.WriteLine("""
                @thermal
                Thermal Status: 1
                Current temperatures from HAL:
                Temperature{mValue=NaN, mType=3, mName=skin, mStatus=0}
                """);
        if (mode == null && i > 0 && i % 5 == 0)
            Console.WriteLine("""
                @thermal
                Thermal Status: 1
                Current temperatures from HAL:
                Temperature{mValue=62.7, mType=0, mName=CPU7, mStatus=0}
                Temperature{mValue=51.6, mType=1, mName=GPU0, mStatus=0}
                Temperature{mValue=41.1, mType=3, mName=skin, mStatus=0}
                """);
        Console.WriteLine("@layers");
        if (mode == "ambiguous") Console.WriteLine(Layer().Replace("#2000", "#1998"));
        if (android) Console.WriteLine(AndroidLayers(mode, i));
        else if (mode != "absent") Console.WriteLine(mode == "replace" && i == 1 ? Layer().Replace("#2000", "#2001") : Layer());
        if (mode == "exit" && i == 1) Console.WriteLine("@exit");
        if (mode == "disconnect" && i == 1) return 1;
        if (mode == "restart" && i == 1) Console.WriteLine("@metrics\n456 (Game) S 4 5 6 7 8 9 10 11 123 13 14 15 16 17 18 19 20 21 23");
        string cpuLines = mode switch
        {
            "bg3" or "sensors" => "1804800 0 1 2 3 4 5\n3200500 6 7",
            "sparse" when i == 0 => "1500000 0 1 2 3 4 5\n2800000 6 7",
            "sparse" => "2700000 7\n900000 5 1 -1 8 bad\n0 0 2\nbad 6\n3100000",
            _ => "800000\n3200500\n2400000\nbad"
        };
        if (i == 0 || mode is not ("test" or "restart"))
            Console.WriteLine($"""
                @metrics
                MemAvailable: 111 kB
                SwapTotal: 222 kB
                SwapFree: 333 kB
                pswpin 444
                pswpout 555
                pgmajfault 1
                workingset_refault_file 666
                8 0 sda 1 2 777 3
                8 1 sda1 1 2 888 3
                VmRSS: 999 kB
                VmSwap: 0 kB
                456 (Days ) Gone) S 4 5 6 7 8 9 10 11 123 13 14 15 16 17 18 19 20 21 22
                @memory
                some avg10=0 total=456
                full avg10=0 total=999
                @io
                some avg10=1 total=789
                @gpu
                1001
                @cpuKhz
                {cpuLines}
                @gpuHz
                680250000
                @clock
                {1700000000123L + i * 500L}000000
                """);
        if (demo) Console.WriteLine("""
            @metrics
            MemTotal: 16777216 kB
            MemFree: 2097152 kB
            Cached: 4194304 kB
            Shmem: 262144 kB
            MemAvailable: 5242880 kB
            VmRSS: 6291456 kB
            VmSwap: 524288 kB
            SwapTotal: 8388608 kB
            SwapFree: 6291456 kB
            @gpu
            3221225472
            @swaps
            Filename Type Size Used Priority
            /dev/block/zram1 partition 123 22 -1
            /dev/block/zram0 partition 8388608 2097152 -2
            @zram
            2147483648 999999999 1073741824 0 0
            """);
        if (mode == "invalidMemory") Console.WriteLine($"""
            @metrics
            MemTotal: 100 kB
            MemFree: 120 kB
            Cached: 40 kB
            Shmem: -10 kB
            SwapTotal: {(i == 0 ? 123 : 0)} kB
            @swaps
            /dev/zram0 partition 123 {(i == 0 ? 999 : 120)} -1
            @zram
            111 222 {(i == 0 ? -1 : 333)}
            """);
        if (mode == "optional")
        {
            Console.WriteLine($$"""@gn 10 {"timestampMs":{{1700000000011L + i * 500L}},"fps":29,"frameTimeP50Ms":-1,"frameTimeP95Ms":"N/A"}""");
            Console.WriteLine("@latency\n8333333\n@end");
            if (i == 1) return 0;
            continue;
        }
        if (mode == "edge")
        {
            long now = 1700000000123L + i * 500L;
            long ts = now - (i switch { 2 => 1100, 6 => 4000, 7 => -3000, _ => 600 });
            if (i == 3) Console.WriteLine("@gn 10 {\"timestampMs\":");
            else if (i != 4) Console.WriteLine($$"""@gn {{(i >= 9 ? 11 : 10)}} {"timestampMs":{{ts}},"fps":{{(i == 8 ? -1 : 30)}}}""");
            Console.WriteLine("@latency\n8333333\n0 0 0\n@end");
            if (i == 10) return 0;
            continue;
        }
        if (mode == "load")
        {
            Console.WriteLine(i switch
            {
                0 => "@cpuStat cpu 10 0 0 10 0 0 0 0 0 0\n@gpuBusy 99 %",
                1 => "@cpuStat cpu 30 0 5 80 5 0 0 0 0 0\n@gpuBusy 0 %",
                2 => "@gn 10 {\"timestampMs\":1700000001100,\"fps\":0,\"cpuUsagePercent\":0,\"gpuUsagePercent\":100}",
                3 => "@gn 10 {\"timestampMs\":1700000001600,\"fps\":29,\"cpuUsagePercent\":-1,\"gpuUsagePercent\":101}\n@gpuBusy 101 %",
                _ => "@cpuStat cpu oops\n@gpuBusy bad"
            });
            Console.WriteLine("@latency\n8333333\n@end");
            if (i == 4) return 0;
            continue;
        }
        if (android)
        {
            long ts = i == 0 ? 1797382722661 : 1797382723161;
            Console.WriteLine($"@clock\n{1797382722661L + (i == 3 ? 2500 : i * 500)}");
            Console.WriteLine($$"""@gn 10 {"timestampMs":{{ts}},"fps":28.90,"frameTimeP50Ms":33.28,"frameTimeP95Ms":41.71,"frameTimeMaxMs":41.75,"slowFrameCount":56,"totalFrameCount":56,"cpuUsagePercent":44.0,"cpuUsageSource":"PROC_STAT","gpuUsagePercent":99.0,"cpuTempC":90,"gpuTempC":95}""");
            Console.WriteLine("@latency\n8333333");
            Console.WriteLine(child ? $"1 {1000000000L + i*33280000L} 2\n1 {1033280000L + i*33280000L} 2" : "0 0 0");
            Console.WriteLine("@end");
            if (i == 3) return 0;
            continue;
        }
        if (demo)
        {
            if (mode == "bg3") Console.WriteLine($$"""@gn 1699999990000 {"timestampMs":{{1700000000011L + i * 500L}},"fps":31.05,"frameTimeP50Ms":33.27,"frameTimeP95Ms":33.57,"frameTimeMaxMs":49.60,"slowFrameCount":2,"totalFrameCount":61}""");
            Console.WriteLine("@latency\n8333333");
            for (int j = 0; j < 128; j++) Console.WriteLine("0\t0\t0");
            Console.WriteLine("@end");
            Thread.Sleep(500);
            continue;
        }
        Console.WriteLine("@latency\n16666667\n0 0 0\n8 9223372036854775807 9\n0 -1 0");
        if (mode == "test")
            Console.WriteLine(i == 0 ? "1\t10\t2\n3 20 4\n3 20 4" : "1 20 2\n3 30 4");
        else if (mode != "empty") for (long n=i*30; n<i*30+100; n++) Console.WriteLine($"1 {1000000000+n*16666667} 2");
        Console.WriteLine("@end");
        if (mode == null) Thread.Sleep(500);
        else if (i == 1) return 0;
    }
}
static string ReadThrough(string end)
{
    var text = new System.Text.StringBuilder();
    while (Console.ReadLine() is { } line) { text.AppendLine(line); if (line == end) break; }
    return text.ToString();
}