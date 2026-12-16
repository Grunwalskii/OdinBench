using System.Diagnostics;
using System.Text.Json;
using OdinBench;

static void Check(bool success, string label)
{
    if (!success) throw new Exception(label);
    Console.WriteLine("OK " + label);
}

AppContext.SetData("OdinBench.TestDevice", "TEST-DEVICE-01");
const long epoch = 1797200000000;
const string ps = " PID RSS NAME\n 15 110 OTHER.EXE\n 411 1000 C:\\games\\My Game.EXE.exe\n";
if (args is ["--hang"])
{
    File.WriteAllText("fixture.tmp", Environment.ProcessId.ToString());
    File.Move("fixture.tmp", "fixture.pid");
    await Task.Delay(5000);
    return 0;
}
if (args is ["--oversize"]) { Console.Write(new string('x', 2048)); return 0; }
if (args is ["--fixture"])
{
    int step = 0;
    var command = "";
    while (Console.ReadLine() is { } line)
    {
        if (line != "echo @end") { command += line + "\n"; continue; }
        if (command.Contains("My Game") || command.Contains(".exe")) return 2;
        if (command.Contains("cd /proc/411")) Console.Write("880\n" + ps + "880\n");
        else if (command.Contains("ps -A")) Console.Write(ps);
        else if (command.Contains("task/[0-9]*")) { Console.Write(Batch(step, start: step == 2 ? 881 : 880)); step++; }
        else return 3;
        Console.WriteLine("@end");
        command = "";
    }
    return 0;
}
if (args is ["--io", var index]) { Console.Write(Io(int.Parse(index))); return 0; }

Check(DeepRecorder.Match(ps, "My Game.exe") == 411, "Unique exact executable with spaces and repeated extension");
Check(DeepRecorder.Match(ps + "21 100 /games/my game.exe\n", "My Game.exe") == null, "Ambiguous match rejected");
Check(DeepRecorder.Match(ps, "Game.exe") == null && DeepRecorder.Match("1;cmd 12 abc.exe", "abc.exe") == null,
    "No substrings or injected pid");

static string Batch(int step, int count = 53, long start = 880, long tidStart = 900)
{
    string rows = "";
    for (int i = 0; i < count; i++)
    {
        var tid = 411 + i;
        var prefix = $"task/{tid}/";
        rows += $"{prefix}stat:{tid} ({(i == 52 ? "DXVK ) compiler" : "game")}) {(i == 51 ? 'D' : 'S')} "
            + string.Concat(Enumerable.Repeat("0 ", 18)) + $"{tidStart + i} 0 0\n"
            + $"{prefix}schedstat:{1000000000L + step * i * 2000000L} {9000000L + step * i * 500000L} 375\n"
            + $"{prefix}status:voluntary_ctxt_switches:\t{91 + step}\n"
            + $"{prefix}status:nonvoluntary_ctxt_switches:\t{7 + step * 2}\n";
    }
    return $"{start}\n{rows}{start}\n{epoch + step * 500}000000\n";
}

var tracker = new DeepRecorder.Tracker(411, 880);
var baseline = tracker.Next(Batch(0), null);
Check(baseline is { DurationMs: 0, ReadBytesDelta: null } && baseline.Threads.All(t => t.CpuMs == null
    && t.WaitMs == null && t.Switches == null), "Baseline has no invented deltas");
var point = tracker.Next(Batch(1), null);
Check(point is { DeviceUnixMs: epoch + 500, Pid: 411, DurationMs: 500, Threads.Count: 53 }
    && point.Threads.Single(t => t.Tid == 463) is { Name: "DXVK ) compiler", CpuMs: 104, WaitMs: 26, Switches: 3 }
    && point.Threads.Single(t => t.Tid == 462).State == "D", "53 threads, scheduler ns, real switches and blocked state");

static string Io(int step, long start = 880, long skew = 20) =>
    $"{start}\nread_bytes: {8192 + 4096 * step}\n{start}\n{epoch + step * 500 - skew}000000\n";
var io = new DeepRecorder.Tracker(411, 880);
Check(io.Next(Batch(0), Io(0))?.ReadBytesDelta == null && io.Next(Batch(1), Io(1))?.ReadBytesDelta == 4096,
    "I/O uses only two adjacent, verified process snapshots");
Check(io.Next(Batch(2), Io(2, 881)) is { ReadBytesDelta: null } noIo && noIo.Status.Contains("I/O")
    && io.Next(Batch(3), Io(3))?.ReadBytesDelta == null && io.Next(Batch(4), Io(4, skew: 450))?.ReadBytesDelta == null,
    "No I/O attributed from wrong process, skipped interval or stale clock");

Check(tracker.Next(Batch(2, start: 881), null) == null && tracker.Next(Batch(1), null) == null,
    "PID reuse and clock regression stop the stream");
Check(tracker.Next(Batch(2, tidStart: 1030), null)!.Threads.All(t => t.CpuMs == null && t.Switches == null),
    "Reused TIDs start a new baseline");
var sparse = new DeepRecorder.Tracker(411, 880);
sparse.Next(Batch(0), Io(0));
var gap = sparse.Next(Batch(6, 100), Io(6));
Check(gap is { Threads.Count: 96, DurationMs: 0, ReadBytesDelta: null } && gap.Status.Contains("96")
    && gap.Threads.All(t => t.WaitMs == null), "Bounded thread set and fresh baseline after outage");
var missing = sparse.Next(Batch(7, 0), null);
Check(missing is { Threads.Count: 0 } && missing.Status.Contains("Threads fehlen"), "No data reported as unavailable");
var disabled = new DeepRecorder.Tracker(411, 880);
for (var i = 0; i < 2; i++)
{
    var text = Batch(i, 1).Replace("1000000000 9000000 375", "0 0 0").Replace("nonvoluntary_ctxt_switches:", "bad:");
    var row = disabled.Next(text, null)!;
    Check(row.Threads.Single() is { CpuMs: null, WaitMs: null, Switches: null } && row.Status.Contains("schedstat"),
        "Disabled counters are not measured zero");
}

var restricted = new DeepRecorder.Tracker(411, 880);
static string WithoutStat(int i) => string.Join('\n', Batch(i, 1).Split('\n').Select(l => l.StartsWith("task/411/stat:")
    ? "task/411/status:Name:\tWorker name\ntask/411/status:State:\tD (disk sleep)" : l));
restricted.Next(WithoutStat(0), null);
Check(restricted.Next(WithoutStat(1), null) is { Threads: [{ Name: "Worker name", State: "D", Switches: 3 }] } fallback
    && fallback.Status.Contains("TID"), "Accessible status when task stat is denied; identity limitation labelled");

var adb = DeepRecorder.AdbInfo("fake-adb");
var helper = DeepRecorder.IoInfo(411);
Check(adb.ArgumentList.SequenceEqual(new[] { "-s", "TEST-DEVICE-01", "shell", "-T", "sh" })
    && !adb.UseShellExecute && helper.FileName == "python" && !helper.UseShellExecute
    && helper.Environment["ODIN_SERIAL"] == "TEST-DEVICE-01" && helper.ArgumentList.Count == 2
    && Path.IsPathFullyQualified(helper.ArgumentList[0]) && helper.ArgumentList[0].EndsWith(Path.Combine("OdinRoot", "odin-root.py"))
    && helper.ArgumentList[1].Contains("/proc/411") && helper.ArgumentList[1].Contains("read_bytes:")
    && !helper.ArgumentList[1].Contains("while"), "Pinned transports and single fixed root read");
Check(!DeepRecorder.Sample.Contains("while") && !DeepRecorder.Sample.Contains("sleep")
    && DeepRecorder.Sample.Contains("grep -H") && DeepRecorder.Sample.Contains("96")
    && DeepRecorder.Sample.Contains("date +%s%N"), "One bounded bulk read per host request; no remote ticker");
static ProcessStartInfo Fixture(params string[] args)
{
    var info = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardError = true,
        RedirectStandardInput = true, UseShellExecute = false, StandardInputEncoding = new System.Text.UTF8Encoding(false) };
    if (Path.GetFileNameWithoutExtension(info.FileName) == "dotnet") info.ArgumentList.Add(typeof(Program).Assembly.Location);
    foreach (var arg in args) info.ArgumentList.Add(arg);
    return info;
}

string folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"))).FullName;
string log = Path.Combine(folder, "deep.jsonl");
try
{
    var path = Environment.GetEnvironmentVariable("PATH");
    var fake = Environment.GetEnvironmentVariable("ODIN_FAKE");
    try
    {
        Environment.SetEnvironmentVariable("PATH", folder);
        Environment.SetEnvironmentVariable("ODIN_FAKE", "bg3");
        await DeepRecorder.RunAsync(folder, "TEST-DEVICE-01", "My Game.exe", default);
        Environment.SetEnvironmentVariable("ODIN_FAKE", null);
        await DeepRecorder.RunAsync(folder, "untrusted", "My Game.exe", default);
        await DeepRecorder.RunAsync(folder, "TEST-DEVICE-01", "My Game.exe", new CancellationToken(true));
        await DeepRecorder.RunAsync(folder, "TEST-DEVICE-01", "My Game.exe", default);
        Check(!File.Exists(log), "No fake, untrusted, canceled or absent source recording");
    }
    finally
    {
        Environment.SetEnvironmentVariable("PATH", path);
        Environment.SetEnvironmentVariable("ODIN_FAKE", fake);
    }
    int reads = 0;
    using var deadline = new CancellationTokenSource(12000);
    await DeepRecorder.RecordAsync(folder, "My Game.exe", Fixture("--fixture"),
        _ => Fixture("--io", (reads++).ToString()), deadline.Token);
    Check(File.Exists(log) && File.ReadAllLines(log).Length == 2, "Stream stops at PID replacement");
    var lines = File.ReadAllLines(log);
    using var json = JsonDocument.Parse(lines[1]);
    Check(json.RootElement.GetProperty("readBytesDelta").GetInt64() == 4096
        && json.RootElement.GetProperty("threads").GetArrayLength() == 53 && !lines[1].Contains("task/"),
        "Live camelCase JSONL contains only derived performance data");
    await DeepRecorder.RecordAsync(folder, "My Game.exe", Fixture("--fixture"), _ => null, deadline.Token);
    Check(File.ReadAllLines(log).SequenceEqual(lines), "Never overwrite or append to an existing capture");
    File.Delete(log);
    int attempts = 0;
    await DeepRecorder.RecordAsync(folder, "My Game.exe", Fixture("--fixture"),
        _ => { attempts++; return Fixture("--oversize"); }, deadline.Token);
    Check(attempts == 1 && File.ReadAllLines(log).Length == 2 && File.ReadAllText(log).Contains("I/O fehlt"),
        "Oversize helper is dropped once; thread capture continues");
    File.Delete(log);

    attempts = 0;
    await DeepRecorder.RecordAsync(folder, "My Game.exe", Fixture("--fixture"),
        _ => { attempts++; return Fixture("--io", "44"); }, deadline.Token);
    Check(attempts == 1 && File.ReadAllLines(log).Length == 2,
        "No repeated helper traffic after invalid or unsynchronized output");
    File.Delete(log);
    foreach (bool stallAdb in new[] { true, false })
    {
        var stall = Fixture("--hang");
        stall.WorkingDirectory = folder;
        using var cancel = new CancellationTokenSource(3000);
        var active = DeepRecorder.RecordAsync(folder, "My Game.exe", stallAdb ? stall : Fixture("--fixture"),
            _ => stall, cancel.Token);
        var pidFile = Path.Combine(folder, "fixture.pid");
        while (!File.Exists(pidFile)) await Task.Delay(10, cancel.Token);
        using var child = Process.GetProcessById(int.Parse(File.ReadAllText(pidFile)));
        cancel.Cancel();
        await active.WaitAsync(TimeSpan.FromSeconds(2));
        Check(child.WaitForExit(500), "Canceled child reaped: " + (stallAdb ? "shell" : "helper"));
        File.Delete(pidFile);
    }
}
finally { Directory.Delete(folder, true); }
return 0;