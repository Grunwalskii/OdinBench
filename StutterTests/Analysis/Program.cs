using OdinBench;
using System.Text.Json;

var folder = Path.Combine(AppContext.BaseDirectory, "fixture-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var samples = Path.Combine(folder, "samples.jsonl");
var deep = Path.Combine(folder, "deep.jsonl");
int passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("OK " + name);
    passed++;
}
try
{
    var report = StutterAnalyzer.Analyze(folder);
    Check(report.Events.Count == 0 && report.Coverage.Contains("samples.jsonl") && report.DeepStatus.Contains("fehlt"),
        "Missing capture is explicit, not fabricated");

    long start = 90_000_000_000L;
    var times = new List<long> { start };
    foreach (var ms in Enumerable.Range(1, 21).Concat(new[] { 50, 100, 200, 201 }))
        times.Add(times[^1] + ms * 1_000_000L);
    File.WriteAllLines(samples, [JsonSerializer.Serialize(new { game = "X (PID 42)", presentNs = times.Take(25) }),
        JsonSerializer.Serialize(new { presentNs = times.Skip(25) })]);
    report = StutterAnalyzer.Analyze(folder);
    Check(report.Game == "X (PID 42)" && report is { Intervals: 25, Over50: 3, Over100: 2, Over200: 1 }
        && report.Events.Select(e => e.DurationMs).SequenceEqual(times.Zip(times.Skip(1), (a,b) => (b-a)/1e6).OrderDescending().Take(20))
        && report.Events[0].RelativeMs == (times[^1] - start)/1e6,
        "Adjacent old batches: strict counts and 20 longest interval ends relative to first present");
    Check(report.Events.All(e => e.Headline is { Length: > 0 and <= 48 }
        && e.Explanation is { Length: > 0 and <= 150 } text && text.Split('\n').Length is 2 or 3),
        "Even legacy frames without telemetry get a compact two- or three-line explanation");

    File.WriteAllText(samples, """
        {"baseline":true,"presentNs":[]}
        {"presentNs":[1000000,2000000]}
        {"gap":true,"presentNs":[300000000,302000000]}
        {"baseline":true,"presentNs":[]}
        {"presentNs":[600000000]}
        {"source":"GameNative","gameNative":{"frameTimeMaxMs":998},"presentNs":[]}
        {"presentNs":[900000000]}
        {"source":"Sensors"}
        {"presentNs":[1200000000]}
        {"reset":true,"presentNs":[1500000000]}
        {"presentNs":[1503000000]}
        """);
    report = StutterAnalyzer.Analyze(folder);
    Check(report.Intervals == 3 && report.Events[0].DurationMs == 3 && report.Coverage.Contains("GameNative")
        && report.Coverage.Contains("Lücken"), "No fabricated intervals over gap, baseline, missing data, GN or reset");

    File.WriteAllText(samples, """
        {"layer":"a","presentNs":[1000000]}
        {"layer":"a","baseline":false,"gap":false,"source":"Sensors","presentNs":[]}
        {"layer":"a","presentNs":[601000000]}
        {"layer":"b","presentNs":[1601000000]}
        {"layer":"b","presentNs":[null,2601000000,2601000000,2602000000]}
        """);
    report = StutterAnalyzer.Analyze(folder);
    Check(report.Intervals == 2 && report.Events[0].DurationMs == 600,
        "Confirmed unchanged ring preserves real pause; layer replacement and invalid timestamp break continuity");

    string live = "{\"presentNs\":[1000000]}\nnot-json\n{\"presentNs\":[301000000]}\n" + new string('x', 500000)
        + "\n{\"presentNs\":[601000000,602000000]}\n{\"presentNs\":[";
    File.WriteAllText(samples, live);
    using (File.Open(samples, FileMode.Append, FileAccess.Write, FileShare.Read))
        report = StutterAnalyzer.Analyze(folder);
    Check(report.Intervals == 1 && report.Coverage.Contains("ungültig") && File.ReadAllText(samples) == live,
        "Read-only while recording; malformed/oversized rows and partial tail do not bridge");

    File.WriteAllText(samples, """
        {"game":"X (PID 42)","baseline":true,"presentNs":[],"deviceUnixMs":10000,"readSectors":10}
        {"presentNs":[987650000000],"deviceUnixMs":10500,"hostElapsedMs":500,"readSectors":2058,"gpuBytes":1048576,"memoryStallUs":500,"ioStallUs":4000,"majorFaults":4,"swapInPages":7,"swapOutPages":6,"refaultPages":20}
        {"presentNs":[987890000000],"deviceUnixMs":11000,"hostElapsedMs":1000,"readSectors":6154,"gpuBytes":34603008,"memoryStallUs":40500,"ioStallUs":19000,"majorFaults":6,"swapInPages":10,"swapOutPages":7,"refaultPages":30,"cpuMHz":3100,"gpuMHz":750,"gpuUsagePercent":98,"cpuUsagePercent":65,"upscaling":{"active":true,"backend":"FSR","gpuMs":3}}
        {"presentNs":[987900000000],"deviceUnixMs":11500,"hostElapsedMs":1500,"readSectors":22538,"gpuBytes":0,"swapOutPages":1}
        """);
    var peak = StutterAnalyzer.Analyze(folder).Events[0];
    Check(new[] { "sda 2 MiB", "KGSL +32 MiB", "RAM-PSI 40 ms", "I/O-PSI 15 ms", "Major Faults 2", "Swap-in 3", "Swap-out 1", "Refaults 10", "3100 MHz", "750 MHz", "98 %", "65 %", "FSR" }
        .All(peak.Evidence.Contains) && peak.Hint.Contains("Speicherdruck") && !peak.Evidence.Contains("8 MiB")
        && peak.Timeline.Contains("Davor") && peak.Timeline.Contains("Danach") && peak.Timeline.Contains("sda 8 MiB")
        && peak.Timeline.Contains("sda 1 MiB") && !peak.Timeline.Contains("Swap-out -"),
        "Peak batch: system deltas, scoped evidence, independent before/after windows, no negative counter reset");
    Check(peak.Before is { SpanMs: 500, SystemReadMiB: 1, GpuDeltaMiB: null }
        && peak.During == new FrameWindow(500, null, 2, 32, 40, 15, 65, 98, null, null, 3, 2)
        && peak.After is { SpanMs: 500, SystemReadMiB: 8, GpuDeltaMiB: -33, MemoryWaitMs: null },
        "Structured sensor deltas: independent scopes, signed graphics memory, missing data stays null");
    Check(peak.Headline == "Verdacht: Speicherdruck im System" && peak.Explanation?.Contains("40 ms") == true,
        "System memory stalls take precedence over a busy GPU");

    File.WriteAllText(deep, """
        {"deviceUnixMs":10500,"pid":42,"durationMs":350,"readBytesDelta":4194304,"threads":[],"status":"OK"}
        {"deviceUnixMs":10800,"pid":99,"durationMs":300,"readBytesDelta":67108864,"threads":[],"status":"OK"}
        {"deviceUnixMs":11000,"pid":42,"durationMs":500,"readBytesDelta":3145728,"threads":[{"tid":42,"name":"Main","cpuMs":440,"waitMs":41,"switches":37,"state":"R"},{"tid":43,"name":"DXVK-compiler","cpuMs":100},{"tid":44,"name":"Disk","state":"D"},{"tid":45,"name":"GC Worker","cpuMs":65}],"status":"Aktiv"}
        {"deviceUnixMs":11100,"pid":42,"durationMs":100,"readBytesDelta":16777216,"threads":[],"status":"OK"}
        {"partial":
        """);
    report = StutterAnalyzer.Analyze(folder);
    peak = report.Events[0];
    Check(new[] { "Prozess 3 MiB", "Main", "440 ms", "41 ms", "37 Wechsel", "Compiler", "Disk", "D-Zustand", "GC" }
        .All(peak.Evidence.Contains) && !peak.Evidence.Contains("Prozess 16 MiB") && !peak.Evidence.Contains("64 MiB")
        && peak.Timeline.Contains("Prozess 4 MiB") && peak.Timeline.Contains("Prozess 16 MiB") && report.DeepStatus.Contains("OK"),
        "Deep: only matching PID and (previous,current] device timestamps, activity and later reads separate");
    Check(peak.Before?.GameReadMiB == 4 && peak.After?.GameReadMiB == 16
        && peak.During is { GameReadMiB: 3, ThreadName: "Main", ThreadWaitMs: 41, SystemReadMiB: 2 },
        "Deep reads and slowest runnable thread stay in their own windows");

    File.WriteAllText(samples, """
        {"presentNs":[1000000],"readSectors":10,"gpuBytes":1048576}
        {"presentNs":[302000000,318000000],"readSectors":10,"gpuBytes":1048576,"upscaling":{"active":true,"stale":true,"backend":"Old"}}
        {"presentNs":[],"readSectors":8202,"gpuBytes":68157440}
        """);
    report = StutterAnalyzer.Analyze(folder);
    Check(report.Events[0].Hint.Contains("danach") && !report.Events[0].Evidence.Contains("Old")
        && !report.Events[0].Evidence.Contains("+64") && report.Events[0].Timeline.Contains("+64")
        && report.Events[1].Hint.Contains("≤ 50 ms"),
        "Do not blame follow-up traffic, stale upscaling or call ordinary short intervals stalls");
    Check(report.Events[0].Headline == "Keine klare Ursache" && report.Events[0].Explanation?.Contains("erst danach") == true,
        "Later reads or allocations alone do not explain a stall");
    Check(report.Events[1].Headline == "Kein auffälliger Ruckler" && report.Events[1].Explanation?.Contains("50 ms") == true,
        "Ordinary interval has no stall diagnosis even if another frame in this batch was slow");

    File.WriteAllText(samples, """
        {"source":"GameNative","gameNative":{"frameTimeMaxMs":399},"presentNs":[]}
        {"source":"Sensors","presentNs":[],"gpuUsagePercent":50}
        """);
    File.WriteAllText(deep, """{"pid":0,"deviceUnixMs":0,"threads":[],"status":"Keine Freigabe"}""");
    report = StutterAnalyzer.Analyze(folder);
    Check(report.Intervals == 0 && report.Events.Count == 0 && report.Coverage.Contains("Sensor")
        && report.Coverage.Contains("Keine Einzelintervalle") && report.DeepStatus.Contains("Keine Freigabe"),
        "Sensor and GN coverage, explicit deep failure without false peaks");

    File.WriteAllText(samples, """
        {"game":"X (PID 42)","presentNs":[1000000],"deviceUnixMs":10500,"readSectors":10}
        {"game":"Y (PID 43)","presentNs":[1001000000,1201000000],"deviceUnixMs":11000,"readSectors":100000}
        {"presentNs":[1202000000],"baseline":true,"deviceUnixMs":11500,"readSectors":200000}
        """);
    report = StutterAnalyzer.Analyze(folder);
    Check(report.Intervals == 1 && report.Events[0].DurationMs == 200 && !report.Events[0].Evidence.Contains("sda"),
        "Never join process or counter windows over a change of identity");

    File.WriteAllText(samples, """
        {"game":"X (PID 42)","presentNs":[1000000],"deviceUnixMs":10500}
        {"presentNs":[235000000],"deviceUnixMs":11000}
        """);
    File.WriteAllText(deep, """
        {"deviceUnixMs":10980,"pid":42,"durationMs":420,"threads":[{"tid":42,"name":"Main","waitMs":76},{"tid":43,"name":"Worker","switches":1250}],"status":"Nur Threads"}
        """);
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.Hint.Contains("CPU-Wartezeit") && peak.Evidence.Contains("1250 Wechsel")
        && peak.Evidence.Contains("76 ms") && !peak.Evidence.Contains("Prozess 0 MiB"),
        "Wait and context switches can be observed independently, missing I/O stays unknown");
    Check(peak.Headline == "Keine klare Ursache" && peak.Explanation?.Contains("76 ms") == true,
        "Maximum runnable wait is context, not proof of a CPU limit");

    File.WriteAllText(samples, """
        {"presentNs":[1000000],"hostElapsedMs":15,"deviceUnixMs":2000,"readSectors":10,"gpuBytes":1048576}
        {"presentNs":[202000000],"hostElapsedMs":501.5,"deviceUnixMs":2500,"readSectors":2,"gpuBytes":-1,"cpuUsagePercent":-1,"gpuUsagePercent":105}
        {"hostElapsedMs":875.25,"readSectors":2,"gpuBytes":0,"cpuUsagePercent":0}
        """);
    File.WriteAllText(deep, """
        {"deviceUnixMs":2450,"pid":42,"readBytesDelta":0,"threads":[{"tid":42,"name":"Main","waitMs":0}]}
        """);
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.During is { GpuDeltaMiB: null, CpuPercent: null, GpuPercent: null, SystemReadMiB: null,
            GameReadMiB: 0, ThreadWaitMs: 0, SpanMs: 500 }
        && peak.After is { GpuDeltaMiB: null, SystemReadMiB: 0, CpuPercent: 0, SpanMs: 373.75 },
        "Measured zero differs from missing or invalid values; host interval when device clock absent");

    File.WriteAllText(samples, """
        {"game":"BG3 (PID 42)","deviceUnixMs":1000,"baseline":true}
        {"deviceUnixMs":1500,"presentNs":[1000000],"gpuBytes":0}
        {"deviceUnixMs":2000,"presentNs":[142000000],"gpuBytes":263926579,"gpuUsagePercent":100}
        {"deviceUnixMs":2500}
        """);
    File.WriteAllText(deep, """
        {"pid":42,"deviceUnixMs":1500,"readBytesDelta":154140672}
        {"pid":42,"deviceUnixMs":1700,"readBytesDelta":1048576,"threads":[{"tid":42,"name":"Main","waitMs":67}]}
        {"pid":42,"deviceUnixMs":2000,"readBytesDelta":14680064,"threads":[{"tid":43,"name":"GC Worker","cpuMs":52,"waitMs":10}]}
        {"pid":42,"deviceUnixMs":2500,"readBytesDelta":60817408}
        """);
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.DurationMs == 141 && peak.Before?.GameReadMiB == 147 && peak.After?.GameReadMiB == 58
        && peak.During is { GameReadMiB: 15, ThreadWaitMs: 67, ThreadName: "Main", GpuDeltaMiB: > 251.6 and < 251.8 }
        && peak.Headline == "Verdacht: Nachladen von Spieldaten"
        && peak.Explanation is { Length: <= 150 } why && why.Contains("147") && why.Contains("15") && why.Contains("251,7"),
        "141 ms: game reads around graphics memory growth outweigh thread wait, GC name and GPU load");

    File.Delete(deep);
    File.WriteAllText(samples, """
        {"deviceUnixMs":1000,"presentNs":[1000000],"gpuBytes":0,"memoryStallUs":100,"readSectors":0}
        {"deviceUnixMs":1500,"presentNs":[608000000],"gpuBytes":403701760,"memoryStallUs":33100,"readSectors":20070}
        {"deviceUnixMs":2000,"readSectors":425574}
        """);
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.DurationMs == 607 && peak.During is { GpuDeltaMiB: 385, GameReadMiB: null, MemoryWaitMs: 33 }
        && peak.After?.SystemReadMiB == 198 && peak.Headline is { Length: <= 48 } title
        && title.StartsWith("Verdacht:") && title.Contains("Nachladen") && !title.Contains("Spieldaten")
        && peak.Explanation is { Length: <= 150 } reason
        && new[] { "385", "33", "9,8", "System", "erst danach 198" }.All(reason.Contains),
        "607 ms without deep: distinguish graphics allocation and memory stalls from subsequent system reads");

    File.WriteAllText(samples, """
        {"deviceUnixMs":1000,"presentNs":[1000000]}
        {"deviceUnixMs":1500,"presentNs":[101000000],"gpuUsagePercent":99}
        """);
    File.WriteAllText(deep, """
        {"pid":42,"deviceUnixMs":1500,"threads":[{"tid":43,"name":"GC Worker","cpuMs":200}]}
        """);
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.Headline == "Keine klare Ursache" && peak.Explanation?.Contains("99 %") == true
        && !peak.Explanation.Contains("GC"), "GPU saturation and a GC name alone are observations, not diagnoses");

    File.Delete(deep);
    File.WriteAllText(samples, """
        {"presentNs":[1000000],"ioStallUs":500}
        {"presentNs":[101000000],"ioStallUs":24000}
        """);
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.Headline?.Contains("System") == true && peak.Explanation?.Contains("23,5 ms") == true,
        "System I/O stalls do not imply the game itself waited");

    File.WriteAllText(samples, """
        {"deviceUnixMs":1000,"baseline":true}
        {"deviceUnixMs":1500,"presentNs":[1000000],"gpuBytes":0}
        {"deviceUnixMs":2000,"presentNs":[201000000],"gpuBytes":268435456}
        {"deviceUnixMs":2500}
        """);
    File.WriteAllText(deep, """{"pid":42,"deviceUnixMs":2500,"readBytesDelta":67108864}""");
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.Headline == "Keine klare Ursache" && peak.Explanation?.Contains("256") == true,
        "Allocation plus only later game reads is not a streaming diagnosis");
    File.WriteAllText(deep, """{"pid":42,"deviceUnixMs":1500,"readBytesDelta":67108864}""");
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.Headline == "Verdacht: Nachladen von Spieldaten" && peak.Explanation?.Contains("davor 64 MiB") == true,
        "A large game read immediately before graphics growth is relevant, not a simultaneous read");

    File.WriteAllText(samples, """
        {"presentNs":[1000000],"gpuBytes":0,"readSectors":0}
        {"presentNs":[201000000],"gpuBytes":268435456,"readSectors":131072}
        """);
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.Headline == "Verdacht: Nachladen" && peak.Explanation?.Contains("System") == true
        && peak.Explanation.Contains("64 MiB") && !peak.Explanation.Contains("Spiel las"),
        "System reads with graphics growth suggest loading without naming the reader");

    File.WriteAllText(samples, """
        {"presentNs":[1000000],"gpuBytes":0,"readSectors":0,"memoryStallUs":0}
        {"presentNs":[201000000],"gpuBytes":9223372036854775807,"readSectors":2222372036854775807,"memoryStallUs":9223372036854775807}
        {"readSectors":9223372036854775807}
        """);
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.Explanation is { Length: > 0 and <= 150 } compact && compact.EndsWith('.'),
        "Even extreme counters fit the explanation without truncation");

    File.WriteAllText(samples, """
        {"presentNs":[1000000],"readSectors":0}
        {"presentNs":[201000000],"readSectors":131072}
        {"readSectors":196608}
        """);
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.Headline == "Keine klare Ursache" && peak.Explanation?.Contains("System") == true
        && peak.Explanation.Contains("64 MiB") && !peak.Explanation.Contains("erst danach"),
        "Reads in both windows are neither a diagnosis nor only later activity");
    File.WriteAllText(samples, """
        {"presentNs":[1000000],"deviceUnixMs":1000,"readSectors":0}
        {"presentNs":[201000000],"deviceUnixMs":1500,"readSectors":131072}
        """);
    File.WriteAllText(deep, """{"pid":42,"deviceUnixMs":1500,"readBytesDelta":16777216}""");
    peak = StutterAnalyzer.Analyze(folder).Events.Single();
    Check(peak.Headline == "Keine klare Ursache" && peak.Explanation?.Contains("Spiel las 16 MiB") == true,
        "Process-specific reads take precedence but alone do not prove a stall");
    Console.WriteLine($"{passed} checks passed");
}
finally { Directory.Delete(folder, recursive: true); }
