using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OdinBench;

public sealed record GameNativeWindow(long TimestampMs, double Fps, double? FrameTimeMaxMs,
    double? FrameTimeP50Ms = null, double? FrameTimeP95Ms = null);

public sealed record Sample(string Game, string Layer, long[] PresentNs, long? AvailableKiB,
    long? SwapTotalKiB, long? SwapFreeKiB, long? SwapInPages, long? SwapOutPages,
    long? MajorFaults, long? ReadSectors, long? MemoryStallUs, long? GpuBytes, long? RssKiB,
    long? VmSwapKiB, long? RefaultPages, long? IoStallUs, long? DeviceUnixMs, int? ThermalStatus)
{
    public long? MemTotalKiB { get; init; }
    public long? MemFreeKiB { get; init; }
    public long? CachedKiB { get; init; }
    public long? ShmemKiB { get; init; }
    public long? SystemUsedKiB => MemTotalKiB - MemFreeKiB is long used && used >= 0 ? used : null;
    public long? HudUsedKiB => SystemUsedKiB - CachedKiB is long used && used >= 0 ? used : null;
    public long? ZramUsedKiB { get; init; }
    public long? ZramTotalKiB { get; init; }
    public long? ZramPhysicalBytes { get; init; }
    public GameNativeWindow? GameNative { get; init; }
    public double? CpuUsagePercent { get; init; }
    public double? GpuUsagePercent { get; init; }
    public double? CpuMHz { get; init; }
    public double?[]? CpuCoreMHz { get; init; }
    public double? GpuMHz { get; init; }
    public double? CpuTempC { get; init; }
    public double? GpuTempC { get; init; }
    public double? SkinTempC { get; init; }
    public string? ContainerInfo { get; init; }
    public string? DisplayResolution { get; init; }
}

public static partial class CaptureSession
{
    static async Task<(string Adb, string Serial)> DiscoverAsync(CancellationToken ct)
    {
        var adb = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => d.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(d => Path.Combine(d, "adb.exe")).FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("adb.exe fehlt. Android Platform-Tools zum PATH hinzufügen.");
        using var scan = Start(adb, "devices");
        List<string> rows;
        try { rows = await Block(scan, null, ct).ConfigureAwait(false); }
        finally { Stop(scan); }
        var targets = rows.Where(l => l.Contains('\t')).ToArray();
        if (targets.Length != 1 || !Regex.IsMatch(targets[0], @"^[a-zA-Z0-9._:\-]+\tdevice$"))
            throw new InvalidOperationException("Genau ein Gerät anschließen und USB-Debugging bestätigen.");
        return (adb, targets[0].Split('\t')[0]);
    }

    public static Task RunAsync(Action<Sample> onSample, CancellationToken cancellationToken) =>
        RunAsync(onSample, cancellationToken, null);

    public static async Task RunAsync(Action<Sample> onSample, CancellationToken cancellationToken,
        Action<string, string>? identified)
    {
        var ct = cancellationToken;
        if (ct.IsCancellationRequested) return;
        try
        {
            var (adb, serial) = await DiscoverAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            using var shell = Start(adb, "-s", serial, "shell", "-T", "sh");
            try
            {
                await Send(shell, "dumpsys display | grep -E '^[[:space:]]*mOverrideDisplayInfo=.*displayId 0,'\ndumpsys thermalservice\nps -A -o PID,RSS,NAME\ndumpsys SurfaceFlinger --list\necho @ready", ct);
                var probe = await Block(shell, "@ready", ct);
                var display = Display(probe);
                var thermal = Thermal(probe);
                var (pid, exe) = Game(probe);
                var game = $"{exe} (PID {pid})";
                identified?.Invoke(serial, exe);
                var target = Layer(probe);
                await Send(shell, $$"""
                    pid={{pid}}
                    surface='{{target.Name}}'
                    dir=/sdcard/Android/data/app.gamenative/files/powercontrol
                    n=0
                    while :; do
                      if [ ! -d /proc/$pid ]; then echo @exit; echo @end; exit; fi
                      echo @layers || exit
                      dumpsys SurfaceFlinger --list | grep -E 'SurfaceView\[app\.gamenative/|gndrm-scanout#'
                      echo @metrics
                      grep -E '^(MemTotal|MemFree|Cached|Shmem|MemAvailable|SwapTotal|SwapFree):' /proc/meminfo
                      grep -E '^(pswpin|pswpout|workingset_refault_file) ' /proc/vmstat
                      grep ' sda ' /proc/diskstats
                      grep -E '^(VmRSS|VmSwap):' /proc/$pid/status
                      cat /proc/$pid/stat
                      echo @swaps
                      cat /proc/swaps
                      echo @zram
                      cat /sys/block/zram0/mm_stat
                      echo @memory
                      cat /proc/pressure/memory
                      echo @io
                      cat /proc/pressure/io
                      echo @gpu
                      cat /sys/class/kgsl/kgsl/proc/$pid/kernel
                      if [ "$n" = 5 ]; then
                        echo @thermal
                        dumpsys thermalservice
                        n=0
                      fi
                      n=$((n+1))
                      read -r stat < /proc/stat && printf '@cpuStat %s\n' "$stat"
                      read -r busy < /sys/class/kgsl/kgsl-3d0/gpu_busy_percentage && printf '@gpuBusy %s\n' "$busy"
                      echo @cpuKhz
                      for policy in /sys/devices/system/cpu/cpufreq/policy*; do
                        read -r khz < "$policy/scaling_cur_freq" || continue
                        read -r cpus < "$policy/affected_cpus" || cpus=
                        printf '%s %s\n' "$khz" "$cpus"
                      done
                      echo @gpuHz
                      cat /sys/class/kgsl/kgsl-3d0/gpuclk
                      id=$(for file in "$dir"/metrics-*.jsonl; do
                        digits=${file##*/metrics-}
                        digits=${digits%.jsonl}
                        case "$digits" in ''|*[!0-9]*) continue ;; esac
                        [ -f "$file" ] && [ ! -L "$file" ] && printf '%s\n' "$digits"
                      done | sort -nr | head -n 1)
                      if [ -n "$id" ]; then
                        tail -c 4096 "$dir/metrics-$id.jsonl" | tail -n 1 | {
                          IFS= read -r row && printf '@gn %s %s\n' "$id" "$row"
                        }
                      fi
                      echo @clock
                      date +%s%N
                      echo @latency
                      if [ -n "$surface" ]; then
                        dumpsys SurfaceFlinger --latency "$surface"
                      fi
                      echo @end || exit
                      sleep 0.45
                    done
                    """, ct);
                var windows = new WindowTracker();
                long? started = null;
                (long Busy, long Idle)? lastCpu = null;
                while (!ct.IsCancellationRequested)
                {
                    var lines = await Block(shell, "@end", ct);
                    if (lines.Contains("@exit")) throw GameEnded();
                    var current = Layer(lines.TakeWhile(l => l != "@metrics"));
                    if (current.Blast != "" && target.Blast != "" && current.Blast != target.Blast)
                        throw new InvalidOperationException("GameNative-Layer gewechselt. Messung neu starten.");
                    // Never attribute the pinned ring to a replacement or a reparented child.
                    var layer = current == target ? target.Name : "";
                    var times = lines.SkipWhile(l => l != "@latency").Skip(1).Select(Fields)
                        .Where(f => f.Length == 3 && long.TryParse(f[0], out _) && long.TryParse(f[2], out _))
                        .Select(f => long.TryParse(f[1], out var t) ? t : 0)
                        .Where(t => t is > 0 and < long.MaxValue).ToArray();
                    if (lines.Contains("@thermal")) thermal = Thermal(lines);
                    if (layer == "") times = [];
                    var sample = Snapshot(lines, game, layer, times, thermal, ref started);
                    var window = windows.Read(lines.FirstOrDefault(l => l.StartsWith("@gn ", StringComparison.Ordinal)), sample.DeviceUnixMs,
                        out var cpu, out var gpu);
                    var ticks = CpuTicks(lines.FirstOrDefault(l => l.StartsWith("@cpuStat ", StringComparison.Ordinal)));
                    if (cpu == null && lastCpu is { } before && ticks is { } after)
                    {
                        long busy = after.Busy - before.Busy, idle = after.Idle - before.Idle;
                        if (busy >= 0 && idle >= 0 && busy + idle > 0) cpu = 100d * busy / (busy + idle);
                    }
                    lastCpu = ticks;
                    gpu ??= GpuBusy(lines.FirstOrDefault(l => l.StartsWith("@gpuBusy ", StringComparison.Ordinal)));
                    if (!ct.IsCancellationRequested) onSample(sample with
                    {
                        DisplayResolution = display, GameNative = window, CpuUsagePercent = cpu, GpuUsagePercent = gpu
                    });
                }
            }
            finally { Stop(shell); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("ADB-Zeitüberschreitung. USB-Verbindung und Freigabe prüfen.");
        }
    }

    static string? Display(IEnumerable<string> probe)
    {
        string? resolution = null;
        foreach (var line in probe)
        {
            var m = Regex.Match(line, @"^mOverrideDisplayInfo=DisplayInfo\{.*?\bdisplayId 0,.*?\breal ([1-9][0-9]{0,4}) x ([1-9][0-9]{0,4}),");
            if (!m.Success) continue;
            string size = $"{m.Groups[1].Value}x{m.Groups[2].Value}";
            if (resolution != null && resolution != size) return null;
            resolution = size;
        }
        return resolution;
    }

    static long? Number(string? s) => long.TryParse(s, out long x) && x >= 0 ? x : null;

    static (long Busy, long Idle)? CpuTicks(string? line)
    {
        if (line == null) return null;
        var fields = Fields(line);
        if (fields.Length < 10 || fields[1] != "cpu") return null;
        // user, nice, system, idle, iowait, irq, softirq, steal. Guest is already included.
        long busy = 0, idle = 0;
        for (int i = 2; i < 10; i++)
        {
            if (Number(fields[i]) is not long ticks || ticks > long.MaxValue / 8) return null;
            if (i is 5 or 6) idle += ticks;
            else busy += ticks;
        }
        return (busy, idle);
    }

    static double? GpuBusy(string? line)
    {
        if (line == null) return null;
        var value = line[9..].Trim();
        if (value.EndsWith('%')) value = value[..^1].TrimEnd();
        return double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent)
            && percent is >= 0 and <= 100 ? percent : null;
    }

    readonly record struct ThermalReading(int? Status, double? Cpu, double? Gpu, double? Skin);

    static ThermalReading Thermal(List<string> lines)
    {
        int? status = int.TryParse(lines.FirstOrDefault(l => l.StartsWith("Thermal Status:"))?.Split(':')[1], out int t) ? t : null;
        // Only the contiguous HAL readings are current, not the cached values or thresholds.
        var sensors = lines.SkipWhile(l => l != "Current temperatures from HAL:").Skip(1)
            .TakeWhile(l => l.StartsWith("Temperature{", StringComparison.Ordinal));
        double? cpu = null, gpu = null, skin = null;
        foreach (var line in sensors)
        {
            var match = Regex.Match(line, @"^Temperature\{mValue=([^,]+),\s*mType=([013]),");
            if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) continue;
            switch (match.Groups[2].Value)
            {
                case "0": cpu = Math.Max(cpu ?? value, value); break;
                case "1": gpu = Math.Max(gpu ?? value, value); break;
                case "3": skin = Math.Max(skin ?? value, value); break;
            }
        }
        return new(status, cpu, gpu, skin);
    }

    static InvalidOperationException GameEnded() => new("Spiel beendet oder neu gestartet. Messung neu starten.");

    static Sample Snapshot(List<string> lines, string game, string layer, long[] times, ThermalReading thermal, ref long? started)
    {
        var counters = new Dictionary<string, long?>();
        double?[]? coreMHz = null;
        string section = "";
        foreach (var line in lines)
        {
            if (line == "@latency") break;
            if (line.StartsWith('@')) { section = line; continue; }
            var f = Fields(line);
            if (section == "@metrics")
            {
                if (f.Length > 5 && f[2] == "sda") counters["read"] = Number(f[5]);
                else if (f.Length > 1 && f[1].StartsWith('('))
                {
                    // /proc/PID/stat: comm may contain spaces and closing parentheses. State is field 3.
                    var tail = Fields(line[(line.LastIndexOf(')') + 1)..]);
                    var ticks = Number(tail.ElementAtOrDefault(19));
                    started ??= ticks;
                    if (tail.FirstOrDefault() is "Z" or "X" || (ticks.HasValue && ticks != started)) throw GameEnded();
                    counters["maj"] = Number(tail.ElementAtOrDefault(9));
                }
                else if (f.Length >= 2) counters[f[0].TrimEnd(':')] = Number(f[1]);
            }
            else if (section == "@swaps" && f.Length >= 4 && f[0] is "/dev/block/zram0" or "/dev/zram0" or "zram0")
            {
                if (Number(f[2]) is long size && size > 0 && Number(f[3]) is long used && used <= size)
                {
                    counters["zramTotal"] = size;
                    counters["zramUsed"] = used;
                }
            }
            else if (section == "@zram" && f.Length >= 3) counters[section] = Number(f[2]);
            else if (section is "@memory" or "@io" && f[0] == "some" && f[^1].StartsWith("total="))
                counters[section] = Number(f[^1][6..]);
            else if (section is "@gpu" or "@gpuHz") counters[section] = Number(line);
            else if (section == "@cpuKhz" && Number(f[0]) is long khz)
            {
                // A bare frequency (old format or unavailable membership) only contributes to the maximum.
                if (khz > (Get(section) ?? -1)) counters[section] = khz;
                if (khz == 0) continue;
                for (int i = 1; i < f.Length; i++)
                {
                    if (Number(f[i]) is not long id || id >= 8) continue;
                    coreMHz ??= new double?[8];
                    coreMHz[id] = khz / 1_000d;
                }
            }
            else if (section == "@clock" && line.Length is 13 or 19) counters[section] = Number(line[..13]);
        }
        long? Get(string name) => counters.GetValueOrDefault(name);
        var total = Get("MemTotal") is > 0 ? Get("MemTotal") : null;
        long? Ram(string key) => Get(key) > total ? null : Get(key);
        bool off = Get("SwapTotal") == 0;
        return new(game, layer, times, Ram("MemAvailable"), Get("SwapTotal"), Get("SwapFree"),
            Get("pswpin"), Get("pswpout"), Get("maj"), Get("read"), Get("@memory"), Get("@gpu"),
            Get("VmRSS"), Get("VmSwap"), Get("workingset_refault_file"), Get("@io"), Get("@clock"), thermal.Status)
        {
            MemTotalKiB = total, MemFreeKiB = Ram("MemFree"), CachedKiB = Ram("Cached"), ShmemKiB = Ram("Shmem"),
            ZramTotalKiB = off ? null : Get("zramTotal"), ZramUsedKiB = off ? null : Get("zramUsed"),
            ZramPhysicalBytes = off ? null : Get("@zram"),
            CpuMHz = Get("@cpuKhz") / 1_000d,
            CpuCoreMHz = coreMHz,
            GpuMHz = Get("@gpuHz") / 1_000_000d,
            CpuTempC = thermal.Cpu,
            GpuTempC = thermal.Gpu,
            SkinTempC = thermal.Skin
        };
    }

    static string[] Fields(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    static (int, string) Game(List<string> lines, bool requireUnique = false)
    {
        var helpers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "start", "winhandler", "tabtip", "explorer", "rpcss", "services", "wineserver", "gamescope",
            "gn-activate", "crs-handler", "winedevice", "wineboot", "winecfg", "wineconsole", "conhost",
            "svchost", "plugplay", "rundll32", "cmd", "taskmgr", "steam", "steamwebhelper", "dllhost",
            "winemenubuilder", "msiexec", "regedit", "crashreportclient", "werfault", "winebrowser" };
        (int pid, string name) game = default;
        long best = -1;
        bool tied = false;
        foreach (var line in lines)
        {
            var f = line.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length != 3 || !int.TryParse(f[0], out int pid) || pid <= 0 || !long.TryParse(f[1], out long rss) || rss < 0 || rss < best) continue;
            var name = Path.GetFileName(f[2]);
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            while (name.EndsWith(".exe.exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (helpers.Contains(name[..^4])) continue;
            if (rss == best) { tied |= (pid, name) != game; continue; }
            tied = false;
            game = (pid, name);
            best = rss;
        }
        if (requireUnique && tied) throw new InvalidOperationException("Kein eindeutiges Spiel erkannt.");
        return best >= 0 ? game : throw new InvalidOperationException("Kein Spiel erkannt. Spiel in GameNative starten.");
    }

    static (string Blast, string Name) Layer(IEnumerable<string> lines)
    {
        // Only an exact ASCII layer name can enter the single-quoted shell assignment.
        const string prefix = @"^(?:RequestedLayerState\{)?";
        const string blast = prefix + @"(SurfaceView\[app\.gamenative/[a-zA-Z0-9_.$]+\]\(BLAST\)#([0-9]+))(?=\s|}|$)";
        const string child = prefix + @"(gndrm-scanout#[0-9]+)\s+parentId=([0-9]+)(?=\s|}|$)";
        string parent = "", id = "";
        var children = new List<(string Name, string Parent)>();
        foreach (var line in lines)
        {
            var match = Regex.Match(line, blast);
            if (match.Success)
            {
                var name = match.Groups[1].Value;
                if (parent != "" && parent != name) return ("", "");
                parent = name;
                id = match.Groups[2].Value;
            }
            else if (Regex.Match(line, child) is { Success: true } scan)
                children.Add((scan.Groups[1].Value, scan.Groups[2].Value));
        }
        var direct = children.Where(c => c.Parent == id).Select(c => c.Name).Distinct().ToArray();
        return (parent, direct.Length switch { 0 => parent, 1 => direct[0], _ => "" });
    }

    static Process Start(string adb, params string[] args)
    {
        var info = new ProcessStartInfo(adb) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in args) info.ArgumentList.Add(a);
        var p = Process.Start(info)!;
        p.BeginErrorReadLine(); // Drain stderr, never expose device identifiers.
        return p;
    }

    static void Stop(Process p)
    {
        try { if (!p.HasExited) { p.Kill(); p.WaitForExit(1000); } }
        catch (InvalidOperationException) { }
    }

    static Task Send(Process p, string script, CancellationToken ct) =>
        p.StandardInput.WriteAsync((script.Replace("\r", "") + "\n").AsMemory(), ct);

    static async Task<List<string>> Block(Process p, string? end, CancellationToken ct)
    {
        var lines = new List<string>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        using var stop = limit.Token.Register(() => Stop(p));
        while (true)
        {
            var line = (await p.StandardOutput.ReadLineAsync(limit.Token).ConfigureAwait(false))?.Trim();
            limit.Token.ThrowIfCancellationRequested();
            if (line == end)
            {
                if (end == null)
                {
                    await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                    if (p.ExitCode != 0) throw new InvalidOperationException("ADB-Gerätesuche fehlgeschlagen. USB-Verbindung prüfen.");
                }
                return lines;
            }
            if (line is null) throw new InvalidOperationException("ADB-Verbindung verloren. USB-Verbindung prüfen.");
            if (line.Length > 0) lines.Add(line);
        }
    }
}