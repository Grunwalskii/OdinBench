using System.Diagnostics;

namespace OdinBench;

internal sealed partial class MainForm : Form
{
    private static readonly Color Ink = Color.FromArgb(239, 244, 250);
    private static readonly Color Muted = Color.FromArgb(163, 179, 199);
    private static readonly Color Card = Color.FromArgb(30, 40, 55);
    private static readonly Color Mint = Color.FromArgb(98, 229, 194);
    private static readonly Color Coral = Color.FromArgb(255, 142, 128);
    private readonly string root;
    private readonly Func<Action<Sample>, CancellationToken, Action<string, string>, Task> capture;
    private const string Brand = "ODINBENCH    /    GAMENATIVE";
    private readonly Label game, status, elapsed, frames, fps, maximum;
    private readonly Button toggle;
    private readonly CheckBox deepAnalysis;
    private readonly Label[] coreClocks = new Label[8];
    private readonly Label cpuUsage, gpuUsage, gpuClock, cpuTemp, gpuTemp, skinTemp, thermal, container;
    private readonly ContainerReader? reader;
    private ContainerSnapshot? snapshot;
    private string? liveContainer;
    private readonly TextBox performance, longest, snapshotView, scalingView;
    private readonly Label scalingStatus;
    private readonly Func<CancellationToken, Task<string>>? scalingRead;
    internal Func<string, string, string, CancellationToken, Task>? RecordDeep { get; set; }
    private string? currentFolder;
    private readonly Stopwatch clock = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    private CancellationTokenSource? active;
    private bool closing;

    public MainForm(string root, Func<Action<Sample>, CancellationToken, Action<string, string>, Task> capture, ContainerReader? reader = null,
        Func<CancellationToken, Task<string>>? scalingRead = null,
        Func<CancellationToken, Task<SnapshotReading>>? takeSnapshot = null,
        Func<string, SnapshotReading, ContainerSnapshot?, SnapshotComparison>? saveSnapshot = null)
    {
        this.root = root;
        this.capture = capture;
        this.reader = reader;
        this.scalingRead = scalingRead;
        // Only the production entry point supplies both real transports. Demos also use CaptureSession.
        if (capture == CaptureSession.RunAsync && scalingRead == ContainerReader.ReadScalingAsync
            && Environment.GetEnvironmentVariable("ODIN_FAKE") == null)
        {
            RecordDeep = DeepRecorder.RunAsync;
            takeSnapshot ??= CaptureSession.TakeSnapshotAsync;
        }
        SuspendLayout();
        Text = "OdinBench";
        BackColor = Color.FromArgb(16, 23, 34);
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(1880, 965);
        AutoScroll = true;
        DoubleBuffered = true;
        Icon = new Icon(typeof(MainForm), "OdinBench.ico");

        Caption("Brand", Brand, 20, 6, 425, 24, 10, Mint, true);
        game = Caption("Game", "Bereit zur Messung", 18, 30, 594, 48, 21, Ink, true);
        status = Caption("Status", "Spiel auf dem Odin öffnen und per USB verbinden. Dann Start oder Snapshot wählen.", 622, 3, 830, 26, 11, Muted);
        InitializeManualSnapshot(takeSnapshot, saveSnapshot ?? SnapshotStore.Save);
        deepAnalysis = new CheckBox
        {
            Name = "DeepAnalysis", Text = "Tiefenanalyse", Checked = false,
            Bounds = new Rectangle(1480, 16, 188, 50), ForeColor = Ink, Font = new Font("Segoe UI", 11, FontStyle.Bold)
        };
        Controls.Add(deepAnalysis);
        toggle = ActionButton("Toggle", "Start", 1680, 16, 180, 50, Mint, BackColor);
        toggle.Click += async (_, _) =>
        {
            if (active == null) await RecordAsync();
            else Stop();
        };

        elapsed = Metric(20, "Elapsed", "Dauer", "00:00:00");
        frames = Metric(196, "Frames", "Frames · Lauf", "0");
        fps = Metric(372, "Fps", "Ø FPS · Lauf", "—");
        maximum = Metric(548, "Maximum", "Max. Lauf · ms", "—");
        fps.ForeColor = Mint;
        SensorLabel("CpuUsagePercentTitle", "CPU · System", 20, 172, 94, 36);
        cpuUsage = SensorLabel("CpuUsagePercent", "—", 114, 172, 62, 36, true);
        SensorLabel("GpuUsagePercentTitle", "GPU · System", 372, 172, 94, 36);
        gpuUsage = SensorLabel("GpuUsagePercent", "—", 466, 172, 62, 36, true);
        SensorLabel("CpuUsageStats", "—", 176, 172, 188, 36);
        SensorLabel("GpuUsageStats", "—", 528, 172, 188, 36);
        cpuUsage.ForeColor = gpuUsage.ForeColor = Mint;
        SensorLabel("CpuMHzTitle", "CPU · MHz (Gruppentakt)", 20, 216, 240, 26);
        for (int id = 0; id < coreClocks.Length; id++)
            coreClocks[id] = SensorLabel($"CpuCore{id}", $"{id}: —", 20 + id % 4 * 60, 242 + id / 4 * 25, 60, 25, true);
        gpuClock = Sensor(268, 80, "GpuMHz", "GPU-Takt");
        cpuTemp = Sensor(354, 76, "CpuTempC", "CPU-Temp.");
        gpuTemp = Sensor(436, 76, "GpuTempC", "GPU-Temp.");
        skinTemp = Sensor(518, 92, "SkinTempC", "Skin");
        thermal = Sensor(616, 100, "ThermalStatus", "ThermalStatus");
        MemoryCard(0, "SystemRam", "RAM inkl. Cache");
        MemoryCard(1, "HudRam", "GameNative HUD");
        MemoryCard(2, "Available", "MemAvailable");
        MemoryCard(3, "Kgsl", "GPU (KGSL)");
        MemoryCard(4, "GameRss", "Spiel-RAM (RSS)");
        MemoryCard(5, "VmSwap", "Spiel · VmSwap");
        MemoryCard(6, "Zram", "ZRAM · logisch");
        MemoryCard(7, "ZramPhysical", "ZRAM · physisch");
        Title("PerformanceTitle", "FPS-Statistik", 20, 462, 344);
        Title("LongestTitle", "Top 20   /   Bildzeiten", 372, 462, 344);
        performance = Output("Performance", "FPS-Statistik", 20, 504, 344, 444, 10.5f, mono: true);
        longest = Output("Longest", "Top 20", 372, 504, 344, 444, 11.5f, mono: true);
        Title("SnapshotTitle", "Container", 732, 90, 448);
        container = Caption("ContainerInfo", "Live · Container unbekannt", 742, 133, 432, 27, 10, Muted);
        snapshotView = Output("Snapshot", "Container", 732, 166, 448, 296, 11.5f);
        Title("UpscalingTitle", "Upscaling", 732, 474, 448);
        scalingStatus = Caption("ScalingStatus", "", 742, 517, 432, 30, 11, Mint, true);
        scalingView = Output("Upscaling", "Upscaling", 732, 552, 448, 396, 11.5f);
        ShowScaling(new(), null, 0, false);
        ShowDetails(null, false);
        snapshotView.Text = DashboardText.Container(null);
        InitializeAnalysis();
        InitializePacing();
        InitializeLayout();
        timer.Tick += (_, _) => UpdateClock();
        FormClosing += (_, e) =>
        {
            if (active == null && pendingSnapshot == null) return;
            e.Cancel = true;
            closing = true;
            toggle.Enabled = false;
            pendingSnapshot?.Cancel();
            if (active != null) Stop();
        };
        ResumeLayout();
        FitDashboard();
    }

    private void Title(string name, string title, int x, int y, int width)
    {
        var heading = Caption(name, title, x, y, width, 42, 13, Mint, true);
        heading.BackColor = Color.FromArgb(25, 49, 56);
        heading.Padding = new Padding(12, 0, 0, 0);
    }

    private TextBox Output(string name, string title, int x, int y, int w, int h, float size, bool mono = false)
    {
        var box = new Readout
        {
            Name = name, AccessibleName = title, ReadOnly = true, Multiline = true,
            WordWrap = true, BorderStyle = BorderStyle.None, BackColor = Card, ForeColor = Ink,
            Bounds = new Rectangle(x, y, w, h), Font = new Font(mono ? "Consolas" : "Segoe UI", size)
        };
        Controls.Add(box);
        return box;
    }

    private Label SensorLabel(string name, string text, int x, int y, int width, int height, bool value = false)
    {
        var label = Caption(name, text, x, y, width, height, 9, value ? Ink : Muted, value);
        label.BackColor = Card;
        label.TextAlign = ContentAlignment.MiddleCenter;
        return label;
    }

    private Label Sensor(int x, int width, string name, string title)
    {
        SensorLabel(name + "Title", title, x, 216, width, 34);
        var value = SensorLabel(name, "—", x, 250, width, 42, true);
        value.Padding = new Padding(0, 0, 0, 5);
        return value;
    }

    private void MemoryCard(int index, string name, string title)
    {
        int x = 20 + index % 4 * 176, y = 300 + index / 4 * 80;
        foreach (var label in new[] {
            Caption(name + "Title", title, x, y, 168, 24, 9.5f, Muted),
            Caption(name, "—", x, y + 24, 168, 25, 10.5f, Ink, true),
            Caption(name + "Peak", "—", x, y + 49, 168, 23, 9.5f, Mint) })
        {
            label.BackColor = Card;
            label.TextAlign = ContentAlignment.MiddleCenter;
        }
    }

    private void ShowMemory(Sample? s, MemoryStats stats)
    {
        void Set(string name, long? current, long? peak, long? capacity = null, bool bytes = false, bool off = false)
        {
            string GiB(long? v) => (v / (bytes ? 1073741824d : 1048576d))?.ToString("0.00") ?? "—";
            string value = capacity == null ? GiB(current) : $"{GiB(current)} / {GiB(capacity)}";
            Controls[name]!.Text = off ? "Aus" : current == null && capacity == null ? "—" : value + " GiB";
            Controls[name + "Peak"]!.Text = peak == null ? "—" :
                (name == "Available" ? "Min. " : "Max. ") + GiB(peak) + " GiB";
        }
        Set("SystemRam", s?.SystemUsedKiB, stats.MaxSystemUsedKiB, s?.MemTotalKiB);
        Set("HudRam", s?.HudUsedKiB, stats.MaxHudUsedKiB);
        Set("Available", s?.AvailableKiB, stats.MinAvailableKiB);
        Set("Kgsl", s?.GpuBytes, stats.MaxGpuBytes, bytes: true);
        Set("GameRss", s?.RssKiB, stats.MaxRssKiB);
        Set("VmSwap", s?.VmSwapKiB, stats.MaxVmSwapKiB);
        Set("Zram", s?.ZramUsedKiB, stats.MaxZramUsedKiB, s?.ZramTotalKiB, off: s?.SwapTotalKiB == 0);
        Set("ZramPhysical", s?.ZramPhysicalBytes, stats.MaxZramPhysicalBytes, bytes: true, off: s?.SwapTotalKiB == 0);
    }

    private sealed class UsageSummary
    {
        private double sum, maximum;
        private int count;
        public string Include(double? value)
        {
            if (value is >= 0 and <= 100)
            {
                sum += value.Value;
                maximum = Math.Max(maximum, value.Value);
                count++;
            }
            return count == 0 ? "—" : $"Ø {sum / count:0.#} %   ·   Max. {maximum:0.#} %";
        }
    }

    private void ShowSensors(Sample? sample)
    {
        static string Format(double? value, string format) => value?.ToString(format) ?? "—";
        for (int id = 0; id < coreClocks.Length; id++)
            coreClocks[id].Text = $"{id}: {Format(sample?.CpuCoreMHz?.ElementAtOrDefault(id), "0")}";
        cpuUsage.Text = Format(sample?.CpuUsagePercent, "0.# '%'");
        gpuUsage.Text = Format(sample?.GpuUsagePercent, "0.# '%'");
        gpuClock.Text = Format(sample?.GpuMHz, "0 'MHz'");
        cpuTemp.Text = Format(sample?.CpuTempC, "0.0 '°C'");
        gpuTemp.Text = Format(sample?.GpuTempC, "0.0 '°C'");
        skinTemp.Text = Format(sample?.SkinTempC, "0.0 '°C'");
        var level = sample?.ThermalStatus;
        thermal.Text = level switch { >= 4 => $"{level} · kritisch", >= 3 => $"{level} · hoch", null => "—", _ => $"Stufe {level}" };
        thermal.ForeColor = level switch { >= 3 => Coral, 2 => Color.Gold, _ => Ink };
        liveContainer = sample?.ContainerInfo;
        UpdateContainer();
    }

    private void UpdateContainer()
    {
        container.Text = snapshot == null ? "Live · Container " + (liveContainer ?? "unbekannt") :
            $"Bei Start · {snapshot.Id}   →   Container" + (liveContainer == null ? "" : "   ·   Live: " + liveContainer);
    }

    private void ShowScaling(Upscaling value, string? display, int count, bool final)
    {
        value = value.WithSelection(snapshot);
        scalingStatus.Text = (final ? "Upscaling zuletzt · " : "Upscaling · ") + DashboardText.ScalingState(value);
        scalingView.Text = DashboardText.Scaling(value, display, snapshot?.Settings.GetValueOrDefault("screenSize"), count, final);
    }

    private void ShowDetails(FrameDetails? details, bool final)
    {
        performance.Text = DashboardText.Performance(details, final);
        longest.Text = DashboardText.Longest(details);
    }

    private Label Caption(string name, string text, int x, int y, int width, int height, float size, Color color, bool bold = false)
    {
        var label = new Label
        {
            Name = name, Text = text, Bounds = new Rectangle(x, y, width, height), ForeColor = color,
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
            AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft
        };
        Controls.Add(label);
        return label;
    }

    private Label Metric(int x, string name, string title, string initial)
    {
        var key = Caption(name + "Title", title, x, 90, 168, 28, 10.5f, Muted);
        var value = Caption(name, initial, x, 118, 168, 46, 19, Ink, true);
        key.BackColor = value.BackColor = Card;
        key.Padding = new Padding(12, 2, 0, 0);
        value.Padding = new Padding(11, 0, 0, 2);
        return value;
    }

    private Button ActionButton(string name, string text, int x, int y, int width, int height, Color fill, Color color)
    {
        var button = new Button
        {
            Name = name, Text = text, Bounds = new Rectangle(x, y, width, height), BackColor = fill,
            ForeColor = color, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 11, FontStyle.Bold), Cursor = Cursors.Hand
        };
        button.FlatAppearance.BorderSize = 0;
        Controls.Add(button);
        return button;
    }

    private void Notify(string text, Color color) => (status.Text, status.ForeColor) = (text, color);
    private void UpdateClock() => elapsed.Text = clock.Elapsed.ToString(@"hh\:mm\:ss");

    private void Stop()
    {
        toggle.Enabled = false;
        Notify("Messung wird gespeichert …", Muted);
        active?.Cancel();
    }

    private async Task RecordAsync()
    {
        using var session = new CancellationTokenSource();
        active = session;
        var recordDeep = deepAnalysis.Checked ? RecordDeep : null;
        currentFolder = null;
        deepAnalysis.Enabled = false;
        snapshot = null;
        snapshotView.Text = DashboardText.Container(null);
        ShowDetails(null, false);
        ShowScaling(new(), null, 0, false);
        ShowPacing(null);
        ShowSensors(null);
        var cpu = new UsageSummary();
        var gpu = new UsageSummary();
        Controls["CpuUsageStats"]!.Text = Controls["GpuUsageStats"]!.Text = "—";
        ShowMemory(null, default);
        toggle.Text = "Stopp";
        toggle.BackColor = Coral;
        game.Text = "Verbinde mit Odin …";
        Notify("Spiel und Anzeige werden ermittelt …", Muted);
        string source = "";
        Controls["FpsTitle"]!.Text = "Ø FPS · Lauf";
        Controls["MaximumTitle"]!.Text = "Max. Lauf · ms";
        frames.Text = "—";
        fps.Text = maximum.Text = "—";
        clock.Restart();
        UpdateClock();
        timer.Start();
        try
        {
            using var log = new RunLog(root);
            currentFolder = log.Folder;
            SelectRun(currentFolder);
            Task? deep = null;
            var progress = new Progress<(Sample Sample, LiveStats Stats, Upscaling Scaling)>(item =>
            {
                if (active != session) return;
                changed = true;
                game.Text = item.Sample.Game;
                ShowPacing(item.Stats.Pacing);
                ShowSensors(item.Sample);
                Controls["CpuUsageStats"]!.Text = cpu.Include(item.Sample.CpuUsagePercent);
                Controls["GpuUsageStats"]!.Text = gpu.Include(item.Sample.GpuUsagePercent);
                ShowScaling(item.Scaling, item.Sample.DisplayResolution, item.Stats.FrameCount, false);
                ShowDetails(item.Stats.Details, false);
                ShowMemory(item.Sample, item.Stats.Memory);
                bool window = item.Stats.Source == "GameNative";
                source = item.Stats.Source switch
                {
                    "GameNative" => "GameNative (~ Fensterwerte)",
                    "SurfaceFlinger" => "SurfaceFlinger · " + (item.Sample.Layer.StartsWith("gndrm-scanout#", StringComparison.Ordinal)
                        ? item.Sample.Layer : "SurfaceView (BLAST)"),
                    _ => "nur Sensoren"
                };
                Controls["FpsTitle"]!.Text = window ? "FPS · Fenster" : "Ø FPS · Lauf";
                Controls["MaximumTitle"]!.Text = window ? "Fenster-Max. · ms" : "Max. Lauf · ms";
                frames.Text = item.Stats.Source == "SurfaceFlinger" ? item.Stats.FrameCount.ToString("N0") : "—";
                fps.Text = item.Stats.Fps?.ToString("N1") ?? "—";
                maximum.Text = item.Stats.MaxFrameMs?.ToString("N1") ?? "—";
                if (!session.IsCancellationRequested) Notify("●  Aufnahme läuft · " + source, Mint);
            });
            IProgress<(Sample, LiveStats, Upscaling)> updates = progress;
            var monitor = scalingRead == null ? null : new ScalingMonitor(scalingRead);
            Task polling = Task.CompletedTask;
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            Task<ContainerSnapshot?>? lookup = null;
            void Display(ContainerSnapshot? result)
            {
                if (active != session || result == null) return;
                snapshot = result;
                snapshotView.Text = DashboardText.Container(snapshot);
                UpdateContainer();
            }
            IProgress<ContainerSnapshot?> found = new Progress<ContainerSnapshot?>(Display);
            async Task<ContainerSnapshot?> Lookup(string serial, string exe)
            {
                var result = await reader!.ReadAsync(serial, exe, reading.Token);
                found.Report(result);
                if (monitor != null && result != null && !reading.IsCancellationRequested)
                    polling = Task.Run(() => monitor.RunAsync(serial, result, reading.Token));
                return result;
            }
            void Identified(string serial, string exe)
            {
                if (recordDeep != null && serial == ContainerReader.Trusted && !reading.IsCancellationRequested)
                    deep ??= Task.Run(async () =>
                    {
                        if (reading.IsCancellationRequested) return;
                        try { await recordDeep(log.Folder, serial, exe, reading.Token); }
                        catch (Exception) { } // Optional source: no diagnostics or raw output in the main capture.
                    });
                if (reader != null) lookup ??= Lookup(serial, exe);
            }
            string? error = null;
            try
            {
                await Task.Run(() => capture(s =>
                {
                    var container = lookup is { IsCompletedSuccessfully: true } ? lookup.Result : null;
                    var stats = log.Append(s, monitor?.Latest, container);
                    updates.Report((s, stats, log.Scaling));
                }, session.Token, Identified));
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            catch (Exception ex) { error = ex.Message; }

            // A result first obtained after process exit cannot identify the measured game reliably.
            reading.Cancel();
            if (lookup != null) Display(await lookup);
            await polling;
            if (deep != null) await deep;
            ShowScaling(log.Scaling, log.DisplayResolution, log.FrameCount, true);
            ShowDetails(log.Details, true);
            // Keep backend exception details on screen, never in the export.
            bool partial = log.Finish(error != null ? "Fehler" : session.IsCancellationRequested ? "Stopp" : "Beendet", error != null, snapshot);
            if (game.Text == "Verbinde mit Odin …") game.Text = "Keine Messdaten";
            if (error != null) Notify("Abbruch: " + error, Coral);
            else if (partial) Notify($"Gespeichert · {source} · SurfaceFlinger-Daten unvollständig.", Muted);
            else Notify($"Messung gespeichert · {source}", Mint);
        }
        catch (Exception)
        {
            game.Text = "Speicherfehler";
            Notify("Speichern nicht abgeschlossen.", Coral);
        }
        finally
        {
            pacingState.Text = "Zuletzt";
            timer.Stop();
            clock.Stop();
            UpdateClock();
            active = null;
            deepAnalysis.Enabled = true;
            toggle.Text = "Start";
            toggle.BackColor = Mint;
            toggle.Enabled = !closing;
            if (closing && pendingSnapshot == null) Close();
            else if (!closing && currentFolder != null) SelectRun(currentFolder);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            snapshotTip.Dispose();
            foreach (var item in layout) item.Control.Font.Dispose();
            Icon?.Dispose();
        }
        base.Dispose(disposing);
    }
}