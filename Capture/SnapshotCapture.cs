using System.Globalization;

namespace OdinBench;

public sealed record SnapshotReading(string Serial, string Game, string Layer, DateTimeOffset StartedUtc,
    double WindowMs, int Frames, double Fps, double? CpuPercent, double? GpuPercent);

public static partial class CaptureSession
{
    public static async Task<SnapshotReading> TakeSnapshotAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var ct = timeout.Token;
        try
        {
            var (adb, serial) = await DiscoverAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            using var shell = Start(adb, "-s", serial, "shell", "-T", "sh");
            try
            {
                await Send(shell, "echo @snapshot\nps -A -o PID,RSS,NAME\ndumpsys SurfaceFlinger --list\necho @ready", ct).ConfigureAwait(false);
                var probe = await Block(shell, "@ready", ct).ConfigureAwait(false);
                var (pid, exe) = Game(probe, requireUnique: true);
                var target = Layer(probe);
                if (target.Name == "") throw new InvalidOperationException("Kein eindeutiger GameNative-Layer für FPS.");
                var started = DateTimeOffset.UtcNow;
                await Send(shell, $$"""
                    pid={{pid}}
                    surface='{{target.Name}}'
                    cat /proc/$pid/stat
                    echo @before
                    dumpsys SurfaceFlinger --latency "$surface"
                    echo @usage
                    clock_cs() {
                      read -r elapsed rest < /proc/uptime || exit 1
                      # Prefix hundredths with 1 so .08 and .09 are not octal.
                      now=$((${elapsed%.*} * 100 + 1${elapsed#*.} - 100))
                    }
                    clock_cs
                    start=$now
                    echo "@elapsed $elapsed"
                    read -r stat < /proc/stat && printf '@cpuStat %s\n' "$stat"
                    for offset in 10 20 30 40 50 60 70 80 90 100; do
                      clock_cs
                      remaining=$((start + offset - now))
                      if [ "$remaining" -gt 0 ]; then
                        sleep "0.$((remaining / 10))$((remaining % 10))"
                      fi
                      read -r busy < /sys/class/kgsl/kgsl-3d0/gpu_busy_percentage && printf '@gpuBusy %s\n' "$busy"
                    done
                    read -r stat < /proc/stat && printf '@cpuStat %s\n' "$stat"
                    read -r elapsed rest < /proc/uptime && echo "@elapsed $elapsed"
                    sleep 0.035
                    echo @after
                    dumpsys SurfaceFlinger --latency "$surface"
                    echo @identity
                    cat /proc/$pid/stat
                    ps -A -o PID,RSS,NAME
                    dumpsys SurfaceFlinger --list
                    echo @end
                    """, ct).ConfigureAwait(false);
                var lines = await Block(shell, "@end", ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                int before = lines.IndexOf("@before"), usage = lines.IndexOf("@usage"), after = lines.IndexOf("@after"), identity = lines.IndexOf("@identity");
                if (before < 0 || usage <= before || after <= usage || identity <= after) throw MissingFrames();
                var final = lines[(identity + 1)..];
                if (before != 1 || final.Count == 0 || ProcessStart(lines[0], pid) != ProcessStart(final[0], pid)
                    || Game(final, requireUnique: true) != (pid, exe)) throw GameEnded();
                if (Layer(final) != target) throw new InvalidOperationException("GameNative-Layer gewechselt. Snapshot erneut versuchen.");
                var first = Presentations(lines[(before + 1)..usage]);
                var last = Presentations(lines[(after + 1)..identity]);
                var sensors = lines[(usage + 1)..after];
                int count = CountPresentations(first, last, sensors);
                var ticks = sensors.Where(l => l.StartsWith("@cpuStat ")).Select(CpuTicks).ToArray();
                double? cpu = null;
                if (ticks is [{ } start, { } end])
                {
                    long busy = end.Busy - start.Busy, idle = end.Idle - start.Idle;
                    if (busy >= 0 && idle >= 0 && busy + idle > 0) cpu = 100d * busy / (busy + idle);
                }
                var loads = sensors.Where(l => l.StartsWith("@gpuBusy ", StringComparison.Ordinal)).Select(GpuBusy).ToArray();
                var gpu = loads.Length == 10 && loads.All(v => v.HasValue) ? loads.Average() : null;
                return new(serial, $"{exe} (PID {pid})", target.Name, started, 1000, count, count, cpu, gpu);
            }
            finally { Stop(shell); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("ADB-Zeitüberschreitung. USB-Verbindung und Freigabe prüfen.");
        }
    }

    static long ProcessStart(string line, int pid)
    {
        // /proc/PID/stat: starttime is field 22; the comm field can itself contain ')'.
        int close = line.LastIndexOf(')');
        if (close < 0 || !line.StartsWith($"{pid} (", StringComparison.Ordinal)) throw GameEnded();
        var tail = Fields(line[(close + 1)..]);
        if (tail.Length < 20 || tail[0] is "X" or "Z" || Number(tail[19]) is not long ticks) throw GameEnded();
        return ticks;
    }

    static InvalidOperationException MissingFrames() =>
        new("Keine verlässlichen FPS für eine volle Sekunde. Snapshot erneut versuchen.");

    static int CountPresentations(List<long> first, List<long> last, List<string> sensors)
    {
        // Uptime includes suspend, unlike present fences. Only check the duration of the sensor loop with it.
        var elapsed = sensors.Where(l => l.StartsWith("@elapsed ", StringComparison.Ordinal))
            .Select(l => decimal.TryParse(l[9..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var t) ? t : -1).ToArray();
        if (elapsed is not [>= 0, >= 0] || elapsed[1] - elapsed[0] is < 0.99m or > 1.10m) throw MissingFrames();

        // Work entirely in presentation time. Require the baseline to survive the ring wrap and
        // the final fence to cover the full second, with limited slack for sleep jitter and fence completion.
        long anchor = first[^1];
        if (!last.Contains(anchor) || last[^1] - anchor is < 1_000_000_000 or > 1_180_000_000) throw MissingFrames();
        int count = last.Count(t => t > anchor && t - anchor <= 1_000_000_000);
        return count > 0 ? count : throw MissingFrames();
    }

    static List<long> Presentations(List<string> lines)
    {
        if (lines.Count < 2 || Number(lines[0]) is not > 0) throw MissingFrames();
        var times = new List<long>();
        bool pending = false;
        foreach (var line in lines.Skip(1))
        {
            var f = Fields(line);
            if (f.Length != 3 || !long.TryParse(f[0], out _) || !long.TryParse(f[1], out var t) || !long.TryParse(f[2], out _))
                throw MissingFrames();
            if (t is <= 0 or long.MaxValue) { pending = times.Count > 0; continue; }
            if (pending || (times.Count > 0 && t < times[^1])) throw MissingFrames();
            if (times.Count == 0 || t != times[^1]) times.Add(t);
        }
        return times.Count > 0 ? times : throw MissingFrames();
    }
}
