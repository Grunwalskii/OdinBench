using System.Text.Json;

namespace OdinBench;

internal static class StutterAnalyzer
{
    private const string Unknown = "Keine klare Zuordnung";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private sealed record Batch(string? Game, long?[]? PresentNs, bool? Baseline, bool? Gap, bool? Reset,
        string? Source, string? Layer, JsonElement? GameNative,
        long? DeviceUnixMs, double? HostElapsedMs, long? ReadSectors, long? MajorFaults,
        long? MemoryStallUs, long? IoStallUs, long? SwapInPages, long? SwapOutPages, long? RefaultPages,
        long? GpuBytes, double? CpuMHz, double? GpuMHz, double? CpuUsagePercent, double? GpuUsagePercent,
        Scale? Upscaling);
    private sealed record Scale(bool? Active, bool? Stale, string? Backend, double? GpuMs, double? HtpMs);

    // Peaks from the same batch share context. Windows do not link to their
    // predecessors, so retaining a peak cannot pin the entire recording.
    private sealed class Context(Window? before, Window current)
    {
        public Window? Before { get; } = before;
        public Window Current { get; } = current;
        public Window? After { get; set; }
    }

    private sealed record Peak(double RelativeMs, double DurationMs, Context Context)
    {
        public StutterEvent Describe()
        {
            var current = Context.Current;
            FrameWindow? before = null, after = null;
            string earlier = Context.Before?.Describe(out _, out before) ?? "—";
            string evidence = current.Describe(out var hint, out var during);
            string later = Unknown;
            string following = Context.After?.Describe(out later, out after) ?? "—";
            if (DurationMs <= 50) hint = "Intervall ≤ 50 ms";
            else if (hint == Unknown && later != Unknown) hint = "Erst danach: " + later;
            string timeline = $"Davor: {earlier}\r\nIm Messfenster: {evidence}\r\nDanach: {following}";
            var (headline, explanation) = DurationMs <= 50
                ? ("Kein auffälliger Ruckler", "Dieses Bild brauchte höchstens 50 ms.\nErst längere Zeiten zählen hier als Ruckler.")
                : Explain(before, during, after);
            return new(RelativeMs, DurationMs, hint,
                $"{evidence}\r\nZeitlicher Zusammenhang im Messfenster des Intervallendes, kein Ursachennachweis.", timeline)
            {
                Before = before, During = during, After = after,
                Headline = headline, Explanation = explanation
            };
        }
    }

    private static (string Headline, string Explanation) Explain(FrameWindow? before, FrameWindow now, FrameWindow? after)
    {
        static string Number(double value) => value > 99999 ? ">99.999"
            : value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');

        // A large allocation is suggestive only with independent reads.
        // A prior read must be substantial; later activity never drives the verdict.
        if (now.GpuDeltaMiB is >= 64 and double gpu && (now.GameReadMiB >= 1 || before?.GameReadMiB >= 16))
        {
            var reads = before?.GameReadMiB is >= 1 and double prior ? $"davor {Number(prior)} MiB" : "";
            if (now.GameReadMiB is >= 1 and double read)
                reads += (reads == "" ? "" : ", ") + $"im Messfenster {Number(read)} MiB";
            return ("Verdacht: Nachladen von Spieldaten",
                $"Das Spiel las {reads}.\nDazu kamen {Number(gpu)} MiB Grafikspeicher.");
        }
        if (now.GpuDeltaMiB is >= 64 and double growth && now.SystemReadMiB is >= 1 and double system)
        {
            var later = after?.SystemReadMiB is double next && next > system ? $", erst danach {Number(next)} MiB" : "";
            var graphics = $"Das Spiel belegte {Number(growth)} MiB mehr Grafikspeicher.";
            var reads = $"Das System las {Number(system)} MiB{later}.";
            if (now.MemoryWaitMs is >= 10 and double memory)
                return ("Verdacht: Nachladen und Speicherdruck",
                    $"{graphics}\nIm System: {Number(memory)} ms Warten auf Speicher.\n{reads}");
            return ("Verdacht: Nachladen", $"{graphics}\n{reads}\nWer die Daten las, ist offen.");
        }
        if (now.MemoryWaitMs is >= 10 and double stall)
            return ("Verdacht: Speicherdruck im System", $"Im System gab es {Number(stall)} ms Wartezeit auf Speicher.\nOb das Spiel selbst warten musste, ist offen.");
        if (now.IoWaitMs is >= 10 and double io)
            return ("Verdacht: Warten auf Daten im System", $"Das System wartete {Number(io)} ms auf Daten.\nOb das Spiel betroffen war, bleibt offen.");
        if (now.GpuDeltaMiB is >= 64 and double allocation)
            return ("Keine klare Ursache", $"Das Spiel belegte {Number(allocation)} MiB mehr Grafikspeicher.\nDas allein erklärt den Ruckler nicht.");
        if (now.ThreadWaitMs is >= 20 and double wait)
            return ("Keine klare Ursache", $"Ein Teil des Spiels wartete {Number(wait)} ms auf die CPU.\nOb das die Bildausgabe bremste, ist offen.");
        if (now.GpuPercent is >= 95 and double load)
            return ("Keine klare Ursache", $"Die GPU war zu {Number(load)} % ausgelastet.\nDas allein erklärt den Ruckler nicht.");
        if (now.GameReadMiB is >= 1 and double gameRead)
            return ("Keine klare Ursache", $"Das Spiel las {Number(gameRead)} MiB.\nOb es darauf warten musste, ist offen.");
        if (now.SystemReadMiB is >= 1 and double systemRead)
            return ("Keine klare Ursache", $"Das System las {Number(systemRead)} MiB.\nOb das Spiel betroffen war, ist offen.");
        if (after is { GameReadMiB: >= 1 } or { SystemReadMiB: >= 1 } or { GpuDeltaMiB: >= 64 })
            return ("Keine klare Ursache", "Die auffälligen Werte liegen erst danach.\nSie erklären den Ruckler nicht.");
        return ("Keine klare Ursache", "Das Bild brauchte länger als 50 ms.\nWarum, zeigen die Messwerte nicht.");
    }

    // Deep deltas may span a different interval than the sensors. Assign by
    // END time on the device clock only; never compare this clock to presentNs.
    private static string AttachDeep(string folder, string? game, List<Peak> peaks)
    {
        var targets = peaks.SelectMany(p => new[] { p.Context.Before, p.Context.Current, p.Context.After })
            .OfType<Window>().Distinct().ToArray();
        int pid = 0, matched = 0;
        int marker = game?.LastIndexOf(" (PID ", StringComparison.Ordinal) ?? -1;
        if (marker >= 0 && game!.EndsWith(')')) int.TryParse(game[(marker + 6)..^1], out pid);
        string? status = null;
        try
        {
            foreach (var point in Rows<DeepPoint>(Path.Combine(folder, "deep.jsonl")))
            {
                if (point == null || (point.Pid > 0 && pid > 0 && point.Pid != pid)) continue;
                if (!string.IsNullOrWhiteSpace(point.Status)) status = point.Status;
                if (point.Pid <= 0 || point.DeviceUnixMs <= 0) continue;
                if (pid == 0) pid = point.Pid;
                bool found = false;
                foreach (var target in targets) found |= target.Attach(point);
                if (found) matched++;
            }
        }
        catch (FileNotFoundException) { return "deep.jsonl fehlt"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "deep.jsonl nicht vollständig lesbar"; }
        return $"Deep: {matched} zugeordnet · {status ?? "Status unbekannt"}";
    }

    private sealed class Activity
    {
        private double? readMiB;
        public double? ReadMiB => readMiB;
        public ThreadPoint? Waiting => waiting;
        private ThreadPoint? hot, waiting, switches, blocked, compiler, gc;
        private double hotWindow;
        private int count;

        public void Add(DeepPoint point)
        {
            count++;
            if (point.ReadBytesDelta >= 0) readMiB = (readMiB ?? 0) + point.ReadBytesDelta / 1048576d;
            foreach (var t in point.Threads ?? [])
            {
                if (t == null || t.Tid <= 0) continue;
                if (t.State == "D") blocked = t;
                if (t.WaitMs >= 0 && (waiting == null || t.WaitMs > waiting.WaitMs)) waiting = t;
                if (t.Switches > (switches?.Switches ?? 0)) switches = t;
                if (!(t.CpuMs > 0)) continue;
                if (t.CpuMs > (hot?.CpuMs ?? 0)) { hot = t; hotWindow = point.DurationMs; }
                string name = t.Name ?? "";
                if (name.Contains("compil", StringComparison.OrdinalIgnoreCase) || name.Contains("shader", StringComparison.OrdinalIgnoreCase)) compiler = t;
                if (name.StartsWith("GC", StringComparison.OrdinalIgnoreCase) || name.Contains(" GC", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("HeapTaskDaemon", StringComparison.OrdinalIgnoreCase)) gc = t;
            }
        }

        public string? Hint => blocked != null ? "Thread im D-Zustand"
            : readMiB >= 1 ? "Leseaktivität (Spiel)"
            : waiting?.WaitMs >= 20 ? "CPU-Wartezeit (Spiel)"
            : compiler?.CpuMs >= 10 ? "Compiler-Hinweis (Name)"
            : gc?.CpuMs >= 10 ? "GC-Hinweis (Name)"
            : hotWindow > 0 && hot?.CpuMs >= hotWindow * 0.9 ? "Hohe Thread-Last" : null;

        public string Describe()
        {
            var parts = new List<string>();
            if (readMiB != null) parts.Add($"Prozess {readMiB:0.######} MiB gelesen");
            if (hot != null) parts.Add(Thread(hot) + (hotWindow > 0 ? $" in {hotWindow:0.#} ms" : ""));
            if (waiting != null && waiting != hot) parts.Add(Thread(waiting));
            if (switches != null && switches != hot && switches != waiting) parts.Add(Thread(switches));
            if (blocked != null) parts.Add($"D-Zustand: {blocked.Name}");
            if (compiler != null) parts.Add($"Compiler? (Name) {compiler.Name} {compiler.CpuMs:0.#} ms");
            if (gc != null) parts.Add($"GC? (Name) {gc.Name} {gc.CpuMs:0.#} ms");
            return $"Deep ({count} eigene Fenster, nach Endzeit): " + (parts.Count == 0 ? "keine Werte" : string.Join(", ", parts));
        }

        private static string Thread(ThreadPoint t)
        {
            string text = $"{t.Name} (TID {t.Tid})";
            if (t.CpuMs >= 0) text += $" CPU {t.CpuMs:0.#} ms";
            if (t.WaitMs >= 0) text += $" Runqueue {t.WaitMs:0.#} ms";
            if (t.Switches >= 0) text += $" {t.Switches} Wechsel";
            return text;
        }
    }

    private sealed class Window(Batch? previous, Batch sample)
    {
        private Activity? activity;
        public bool Attach(DeepPoint point)
        {
            if (!(previous?.DeviceUnixMs > 0 && previous.DeviceUnixMs < point.DeviceUnixMs
                && point.DeviceUnixMs <= sample.DeviceUnixMs)) return false;
            (activity ??= new()).Add(point);
            return true;
        }

        private static long? Delta(long? a, long? b) => a >= 0 && b >= a ? b - a : null;

        public string Describe(out string hint, out FrameWindow data)
        {
            var system = new List<string>();
            var game = new List<string>();
            var memory = Delta(previous?.MemoryStallUs, sample.MemoryStallUs) / 1000d;
            var io = Delta(previous?.IoStallUs, sample.IoStallUs) / 1000d;
            var sectors = Delta(previous?.ReadSectors, sample.ReadSectors);
            var faults = Delta(previous?.MajorFaults, sample.MajorFaults);
            var swapIn = Delta(previous?.SwapInPages, sample.SwapInPages);
            var swapOut = Delta(previous?.SwapOutPages, sample.SwapOutPages);
            double? gpu = sample.GpuBytes >= 0 && previous?.GpuBytes >= 0
                ? (sample.GpuBytes - previous.GpuBytes) / 1048576d : null;
            if (memory != null) system.Add($"RAM-PSI {memory:0.###} ms");
            if (io != null) system.Add($"I/O-PSI {io:0.###} ms");
            if (sectors != null) system.Add($"sda {sectors / 2048d:0.#######} MiB gelesen"); // 512 B per sector
            if (swapIn != null) system.Add($"Swap-in {swapIn} Seiten");
            if (swapOut != null) system.Add($"Swap-out {swapOut} Seiten");
            if (Delta(previous?.RefaultPages, sample.RefaultPages) is long refaults) system.Add($"Refaults {refaults} Seiten");
            if (faults != null) game.Add($"Major Faults {faults}");
            if (gpu != null) game.Add($"KGSL {gpu:+0.##;-0.##;0} MiB");
            AddLoad("CPU", sample.CpuMHz, sample.CpuUsagePercent);
            AddLoad("GPU", sample.GpuMHz, sample.GpuUsagePercent);
            if (sample.Upscaling is { Active: true, Stale: not true } u)
            {
                var scale = $"Upscaling aktiv {u.Backend}";
                if (u.GpuMs >= 0) scale += $" GPU {u.GpuMs:0.###} ms";
                if (u.HtpMs >= 0) scale += $" HTP {u.HtpMs:0.###} ms";
                game.Add(scale);
            }
            // Rank observations, not diagnoses. Small incidental reads and an
            // allocation alone are not evidence of an I/O or memory bottleneck.
            hint = memory >= 10 ? "Speicherdruck (System)"
                : activity?.Hint is string detail ? detail
                : faults > 0 && io >= 5 ? "Major Faults + I/O-Druck"
                : io >= 10 ? "I/O-Druck (System)"
                : swapIn > 0 || swapOut > 0 ? "Swap-Aktivität (System)"
                : faults > 0 ? "Major Faults (Spiel)"
                : gpu >= 16 ? "KGSL-Zuwachs (Spiel)"
                : sample.GpuUsagePercent is >= 95 and <= 100 ? "Hohe GPU-Last"
                : sample.CpuUsagePercent is >= 95 and <= 100 ? "Hohe CPU-Last"
                : sectors >= 2048 ? "Leseaktivität (System)" : Unknown;
            var parts = new List<string>();
            if (sample.HostElapsedMs >= 0) parts.Add($"bis +{sample.HostElapsedMs:0} ms");
            double? width = sample.DeviceUnixMs - previous?.DeviceUnixMs ?? sample.HostElapsedMs - previous?.HostElapsedMs;
            data = new(width > 0 ? width : null, activity?.ReadMiB, sectors / 2048d, gpu, memory, io,
                Percent(sample.CpuUsagePercent), Percent(sample.GpuUsagePercent),
                activity?.Waiting?.WaitMs, activity?.Waiting?.Name, swapIn, faults);
            if (width > 0) parts.Add($"Δ {width:0} ms");
            if (game.Count > 0) parts.Add("Spiel: " + string.Join(", ", game));
            if (system.Count > 0) parts.Add("System: " + string.Join(", ", system));
            if (activity != null) parts.Add(activity.Describe());
            return parts.Count == 0 ? "Keine Messwerte" : string.Join(" · ", parts);

            static double? Percent(double? value) => value is >= 0 and <= 100 ? value : null;

            void AddLoad(string name, double? mhz, double? usage)
            {
                string load = Percent(usage) != null ? $" {usage:0.#} %" : "";
                if (mhz > 0) load += $" {mhz:0} MHz";
                if (load != "") system.Add(name + load);
            }
        }
    }

    // Fix the read horizon at open time. Skip an oversized line as a single
    // discontinuity rather than buffering an unbounded or still-growing file.
    private static IEnumerable<T?> Rows<T>(string file) where T : class
    {
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);
        var line = new byte[256 * 1024];
        int size = 0;
        long remaining = input.Length;
        while (remaining-- > 0 && input.ReadByte() is >= 0 and var b)
        {
            if (b != '\n')
            {
                if (size < line.Length) line[size++] = (byte)b;
                continue;
            }
            yield return Parse();
            size = 0;
        }
        if (size != 0) yield return Parse();

        T? Parse()
        {
            if (size == line.Length) return null;
            var bytes = line.AsSpan(0, size);
            if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
            try { return JsonSerializer.Deserialize<T>(bytes, Json); }
            catch (JsonException) { return null; }
        }
    }

    public static StutterReport Analyze(string folder)
    {
        string? game = null, layer = null;
        bool mixed = false;
        long first = 0, last = 0;
        int count = 0, over50 = 0, over100 = 0, over200 = 0;
        int gaps = 0, windows = 0, sensors = 0, invalid = 0;
        var peaks = new List<Peak>(21);
        Batch? previous = null;
        Context? context = null;
        var coverage = "samples.jsonl fehlt";
        var file = Path.Combine(folder, "samples.jsonl");
        try
        {
            foreach (var batch in Rows<Batch>(file))
            {
                if (batch == null) invalid++;
                bool newGame = batch?.Game != null && game != null && batch.Game != game;
                if (newGame) mixed = true;
                game = batch?.Game ?? game;
                if (batch?.Source == "GameNative" || batch?.GameNative != null) windows++;
                else if (batch?.Source == "Sensors") sensors++;
                // RunLog emits no fresh times for an unchanged ring. Only explicit
                // overlap (not a missing ring) permits keeping its last presentation.
                bool stationary = batch is { Gap: false, Baseline: false, PresentNs.Length: 0, Layer.Length: > 0 }
                    && layer == batch.Layer;
                bool changed = layer != null && batch?.Layer != null && batch.Layer != layer;
                layer = batch?.Layer;
                if (changed || newGame || batch?.Gap == true || batch?.Baseline == true || batch?.Reset == true
                    || (!stationary && batch?.PresentNs is not { Length: > 0 }))
                {
                    if (last != 0) gaps++;
                    last = 0;
                }
                if (batch == null || newGame || batch.Reset == true || batch.Baseline == true)
                {
                    previous = null;
                    context = null;
                }
                if (batch == null) continue;
                var window = new Window(previous, batch);
                if (context != null) context.After = window;
                context = new(context?.Current, window);
                previous = batch;
                foreach (var time in batch.PresentNs ?? [])
                {
                    if (time is not long end || end <= 0 || end == long.MaxValue)
                    {
                        if (last != 0) gaps++;
                        last = 0;
                        continue;
                    }
                    if (first == 0) first = end;
                    var ns = end - last;
                    bool contiguous = last > 0 && ns > 0;
                    last = end;
                    if (!contiguous) continue;
                    count++;
                    if (ns > 50_000_000) over50++;
                    if (ns > 100_000_000) over100++;
                    if (ns > 200_000_000) over200++;
                    var ms = ns / 1e6;
                    if (peaks.Count == 20 && ms <= peaks[^1].DurationMs) continue;
                    int rank = peaks.FindIndex(p => p.DurationMs < ms);
                    peaks.Insert(rank < 0 ? peaks.Count : rank, new((end - first) / 1e6, ms, context));
                    if (peaks.Count > 20) peaks.RemoveAt(20);
                }
            }
            coverage = (count > 0 ? "SurfaceFlinger" : "Keine Einzelintervalle") + $" · Lücken: {gaps}";
            if (windows > 0) coverage += $" · GameNative-Fenster: {windows} (ausgeschlossen)";
            if (sensors > 0) coverage += $" · Nur Sensoren: {sensors}";
            if (invalid > 0) coverage += $" · {invalid} ungültig/unvollständig";
        }
        catch (FileNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { coverage = "samples.jsonl nicht vollständig lesbar"; }
        string deep = mixed ? "Deep: mehrere Prozesse, keine Zuordnung" : AttachDeep(folder, game, peaks);
        return new(mixed ? "Mehrere Prozesse" : game ?? "Unbekannt", count, over50, over100, over200, coverage, deep,
            peaks.Select(p => p.Describe()).ToArray());
    }
}
