using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OdinBench;

internal static class DeepRecorder
{
    private static long? Number(string value) => long.TryParse(value, NumberStyles.None,
        CultureInfo.InvariantCulture, out long n) ? n : null;

    internal static int? Match(string ps, string exe)
    {
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        int? match = null;
        foreach (var line in ps.Split('\n'))
        {
            var fields = line.Trim().Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 3 || Number(fields[0]) is not long pid || pid is <= 0 or > int.MaxValue
                || Number(fields[1]) == null) continue;
            var name = Path.GetFileName(fields[2].Replace('\\', '/'));
            while (name.EndsWith(".exe.exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (!name.Equals(exe, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null) return null;
            match = (int)pid;
        }
        return match;
    }

    private const int MaxThreads = 96;

    private sealed class Counters
    {
        public long? Born, Cpu, Wait, Voluntary, Forced;
        public string Name = "?";
        public string? State;

        public void Parse(int tid, string field, string text)
        {
            switch (field)
            {
                case "stat":
                    // comm may itself contain spaces and closing parentheses. Field 22 is starttime.
                    int left = text.IndexOf('('), right = text.LastIndexOf(')');
                    if (left < 1 || right <= left || Number(text[..left].Trim()) != tid) break;
                    var stat = text[(right + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (stat.Length < 20 || stat[0].Length != 1) break;
                    Born = Number(stat[19]);
                    State = stat[0];
                    Name = text[(left + 1)..right];
                    break;
                case "schedstat":
                    var sched = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (sched.Length != 3 || Number(sched[2]) is not > 0) break;
                    Cpu = Number(sched[0]);
                    Wait = Number(sched[1]);
                    break;
                case "status":
                    var pair = text.Split(':', 2);
                    if (pair.Length != 2) break;
                    if (pair[0] == "Name" && Born == null) Name = pair[1].Trim();
                    if (pair[0] == "State" && pair[1].Trim() is { Length: > 0 } state) State = state[..1];
                    if (pair[0] == "voluntary_ctxt_switches") Voluntary = Number(pair[1].Trim());
                    if (pair[0] == "nonvoluntary_ctxt_switches") Forced = Number(pair[1].Trim());
                    break;
            }
        }
    }

    private static long? Delta(long? now, long? before) => now >= before ? now - before : null;

    internal sealed class Tracker(int pid, long start)
    {
        private Dictionary<int, Counters> previous = [];
        private long lastTime;
        private long? lastBytes;
        internal bool HasIo => lastBytes.HasValue;

        private long? ReadBytes(string? io, long time)
        {
            if (io?.Trim().Split('\n') is not [var before, var counter, var after, var clock]
                || Number(before) != start || Number(after) != start || !counter.StartsWith("read_bytes:", StringComparison.Ordinal)
                || Number(clock) / 1_000_000 is not long when || Math.Abs(when - time) > 150) return null;
            return Number(counter[11..].Trim());
        }

        internal DeepPoint? Next(string batch, string? io)
        {
            var lines = batch.Trim().Split('\n');
            if (lines.Length < 3 || Number(lines[0]) != start || Number(lines[^2]) != start
                || Number(lines[^1]) / 1_000_000 is not long time || time <= lastTime) return null;
            if (time - lastTime > 1200)
            {
                previous.Clear();
                lastBytes = null;
                lastTime = 0;
            }
            var current = new Dictionary<int, Counters>();
            foreach (var line in lines)
            {
                if (!line.StartsWith("task/", StringComparison.Ordinal)) continue;
                int slash = line.IndexOf('/', 5), colon = line.IndexOf(':');
                if (slash < 6 || colon <= slash || Number(line[5..slash]) is not long id
                    || id is <= 0 or > int.MaxValue) continue;
                int tid = (int)id;
                if (!current.TryGetValue(tid, out var item))
                {
                    if (current.Count >= MaxThreads) continue;
                    current.Add(tid, item = new());
                }
                item.Parse(tid, line[(slash + 1)..colon], line[(colon + 1)..]);
            }
            var threads = new List<ThreadPoint>();
            foreach (var (tid, c) in current)
            {
                if (c.Born == null && (c.Name == "?" || c.State == null)) continue;
                previous.TryGetValue(tid, out var old);
                if (old?.Born != c.Born || (c.Born == null && old?.Name != c.Name)) old = null;
                threads.Add(new(tid, c.Name, Delta(c.Cpu, old?.Cpu) / 1e6, Delta(c.Wait, old?.Wait) / 1e6,
                    Delta(c.Voluntary, old?.Voluntary) + Delta(c.Forced, old?.Forced), c.State));
            }
            long duration = lastTime == 0 ? 0 : time - lastTime;
            previous = current;
            lastTime = time;
            long? bytes = ReadBytes(io, time), delta = Delta(bytes, lastBytes);
            lastBytes = bytes;
            string status = threads.Count == 0 ? "Threads fehlen" : duration == 0 ? "Basis" : "Threads";
            if (current.Count == MaxThreads) status += $" · Limit {MaxThreads}";
            if (current.Values.Any(c => c.Born == null)) status += " · nur TID/Name";
            if (current.Values.Any(c => c.Cpu == null || c.Wait == null)) status += " · schedstat lückenhaft";
            if (current.Values.Any(c => c.Voluntary == null || c.Forced == null)) status += " · Wechsel lückenhaft";
            return new(time, pid, duration, delta, threads, status + (delta != null ? " · I/O" :
                bytes == null ? " · I/O fehlt" : " · I/O-Basis"));
        }
    }

    private static readonly string Trusted = DeviceBinding.Serial;
    private const string Probe = "ps -A -o PID,RSS,NAME";

    // Stay in the original proc directory even if the numeric PID is subsequently recycled.
    private static string Pin(int pid) => "cd /proc/" + pid.ToString(CultureInfo.InvariantCulture) + " || exit 1\n" + """
        identity() {
          IFS= read -r row < stat || exit 1
          set -- ${row##*) }
          echo "${20}"
        }
        identity
        """;

    // One grep for the whole task set. No fork per thread, remote timer, background job or file.
    internal static readonly string Sample = $$"""
        identity
        set --
        n=0
        for d in task/[0-9]*; do
          [ "$n" -lt {{MaxThreads}} ] || break
          set -- "$@" "$d/stat" "$d/schedstat" "$d/status"
          n=$((n+1))
        done
        grep -HE '^([0-9]|Name:|State:|voluntary_ctxt_switches:|nonvoluntary_ctxt_switches:)' "$@" 2>/dev/null
        identity
        date +%s%N
        """;

    internal static ProcessStartInfo AdbInfo(string adb) => new(adb)
    {
        ArgumentList = { "-s", Trusted, "shell", "-T", "sh" },
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
        RedirectStandardOutput = true, RedirectStandardError = true,
        StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
    };

    internal static ProcessStartInfo IoInfo(int pid)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OdinRoot", "odin-root.py");
        string command = Pin(pid) + "\ngrep '^read_bytes:' io || exit 1\nidentity\ndate +%s%N";
        var info = new ProcessStartInfo("python")
        {
            ArgumentList = { path, command.Replace("\r", "") }, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.Environment["ODIN_SERIAL"] = Trusted;
        return info;
    }

    private static void Stop(Process child)
    {
        try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        catch (Exception) { }
    }

    private static async Task<string?> Snapshot(ProcessStartInfo info, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(400);
            token.ThrowIfCancellationRequested();
            using var child = Process.Start(info)!;
            using var stop = timeout.Token.Register(() => Stop(child));
            try
            {
                var buffer = new byte[1025];
                var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
                var n = await child.StandardOutput.BaseStream.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token);
                if (n == buffer.Length) return null;
                await Task.WhenAll(errors, child.WaitForExitAsync(timeout.Token));
                return child.ExitCode == 0 ? Encoding.UTF8.GetString(buffer, 0, n).Replace("\r", "") : null;
            }
            finally { Stop(child); }
        }
        catch (Exception) { return null; }
    }

    private static async Task<string> Request(Process shell, string command, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(2500);
        using var stop = limit.Token.Register(() => Stop(shell));
        string block = command.Replace("\r", "") + "\necho @end\n";
        await shell.StandardInput.WriteAsync(block.AsMemory(), limit.Token);
        var response = new StringBuilder();
        var buffer = new char[4096];
        while (response.Length < 256 * 1024)
        {
            int count = await shell.StandardOutput.ReadAsync(buffer.AsMemory(), limit.Token);
            if (count == 0) throw new EndOfStreamException();
            response.Append(buffer, 0, count);
            if (buffer[count - 1] != '\n') continue;
            var tail = response.ToString(Math.Max(0, response.Length - 7), Math.Min(7, response.Length)).Replace("\r", "");
            if (tail == "@end\n" || tail.EndsWith("\n@end\n", StringComparison.Ordinal))
                return response.ToString().Replace("\r", "")[..^5].Trim();
        }
        throw new InvalidDataException();
    }

    internal static async Task RecordAsync(string folder, string exe, ProcessStartInfo adb,
        Func<int, ProcessStartInfo?> getIo, CancellationToken token)
    {
        try
        {
            string file = Path.Combine(folder, "deep.jsonl");
            if (token.IsCancellationRequested || File.Exists(file)) return;
            using var shell = Process.Start(adb)!;
            try
            {
                _ = shell.StandardError.BaseStream.CopyToAsync(Stream.Null);
                if (Match(await Request(shell, Probe, token), exe) is not int pid) return;
                var pin = (await Request(shell, Pin(pid) + "\n" + Probe + "\nidentity", token)).Split('\n');
                if (pin.Length < 3 || Number(pin[0]) is not long start || start <= 0 || Number(pin[^1]) != start
                    || Match(string.Join('\n', pin[1..^1]), exe) != pid) return;

                using var output = new StreamWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write,
                    FileShare.Read)) { AutoFlush = true };
                var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
                var tracker = new Tracker(pid, start);
                bool tryIo = true;
                while (!token.IsCancellationRequested)
                {
                    var clock = Stopwatch.StartNew();
                    var info = tryIo ? getIo(pid) : null;
                    var io = info == null ? null : await Snapshot(info, token);
                    token.ThrowIfCancellationRequested();
                    var point = tracker.Next(await Request(shell, Sample, token), io);
                    if (point == null) break;
                    tryIo = tracker.HasIo; // No retry storm on an unavailable or out-of-sync bridge.
                    output.WriteLine(JsonSerializer.Serialize(point, json));
                    await Task.Delay(Math.Max(100, 500 - (int)clock.ElapsedMilliseconds), token);
                }
            }
            finally
            {
                // No further commands are queued. EOF releases the idle remote shell.
                try { shell.StandardInput.Close(); await shell.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(200)); }
                catch (Exception) { Stop(shell); }
            }
        }
        catch (Exception) { } // Optional source: never fail capture or expose device/helper output.
    }

    public static Task RunAsync(string folder, string serial, string exe, CancellationToken token)
    {
        if (Trusted.Length == 0 || serial != Trusted || token.IsCancellationRequested || Environment.GetEnvironmentVariable("ODIN_FAKE") != null
            || string.IsNullOrWhiteSpace(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Task.CompletedTask;

        return Task.Run(async () =>
        {
            try
            {
                var adb = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                    .Select(d => d.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
                    .Select(d => Path.Combine(d, "adb.exe")).FirstOrDefault(File.Exists);
                if (adb == null || !Directory.Exists(folder)) return;
                await RecordAsync(folder, exe, AdbInfo(adb), pid =>
                {
                    var info = IoInfo(pid);
                    string path = info.ArgumentList[0];
                    return Path.IsPathFullyQualified(path) && File.Exists(path) ? info : null;
                }, token);
            }
            catch (Exception) { } // Missing optional tools or inaccessible directory.
        });
    }
}