using System.Text;

namespace OdinBench;

internal static class DashboardText
{
    public static string Performance(FrameDetails? d, bool final)
    {
        var text = new StringBuilder();
        text.AppendLine(final ? "Ergebnis  ·  Gesamte Messung" : "LIVE  ·  Seit Messbeginn");
        void Value(string label, double? value, string unit = "ms") =>
            text.AppendLine($"{label,-21}{(value?.ToString("N2") ?? "—"),11} {unit}");
        if (d?.Windows is { } w)
        {
            text.AppendLine($"GameNative  ·  ~ {w.WindowCount:N0} Fenster");
            Value("Median der FPS", w.MedianFps, "FPS");
            Value("Fenster-Maximum", w.WindowMaxMs);
            Value("P50 · letztes Fenster", w.LastP50Ms);
            Value("P95 · letztes Fenster", w.LastP95Ms);
            text.AppendLine("Überlappende Fenster:")
                .AppendLine("keine exakten Lows oder Hänger.");
        }
        if (d is not { IntervalCount: > 0 })
        {
            if (d?.Windows == null) text.AppendLine("Noch keine gültigen Bildzeiten.");
            return text.ToString();
        }
        text.AppendLine($"SurfaceFlinger  ·  {d.IntervalCount:N0} Intervalle");
        if (d.Windows != null) text.AppendLine("Nur Abschnitte mit Einzelbildern");
        Value("Durchschnitt", d.Fps, "FPS");
        Value("1 % Low", d.Low1Fps, "FPS");
        Value("0,1 % Low", d.Low0_1Fps, "FPS");
        Value("P99", d.P99Ms);
        Value("P99,9", d.P99_9Ms);
        Value("Maximum", d.MaxFrameMs);
        text.AppendLine($"Über  50 ms {d.Over50Ms,22:N0}")
            .AppendLine($"Über 100 ms {d.Over100Ms,22:N0}").AppendLine($"Über 200 ms {d.Over200Ms,22:N0}");
        if (d.IntervalCount < 1000) text.AppendLine("Stichprobe < 1.000 Intervalle.");
        return text.ToString();
    }

    public static string Longest(FrameDetails? d)
    {
        if (d is not { IntervalCount: > 0 }) return "Keine Einzelbilder von SurfaceFlinger.\r\nFensterwerte liefern keine Einzelereignisse.";
        var b = new StringBuilder("Ende ab erstem Bild      Dauer\r\n");
        int rank = 0;
        foreach (var i in d.LongestIntervals)
            b.AppendLine($"{++rank,2}.  +{i.RelativeMs / 1000,0:0.000} s".PadRight(18) + $"{i.DurationMs,11:N2} ms");
        return b.ToString();
    }

    public static string ScalingState(Upscaling s) => s switch
    {
        { Stale: true, State: "disabled" } => "Aus · Status veraltet",
        { Stale: true, State: "standby" } => "Zuletzt Standby · veraltet",
        { Stale: true } => "Unbekannt · veraltet",
        { Active: true } => "Aktiv · " + (s.BackendTag ?? s.Backend ?? s.Processor ?? "—"),
        { State: "disabled" } => "Aus",
        { State: "standby" } => "Standby",
        _ => "Unbekannt"
    };

    private static string BackendName(string? id) => id?.ToLowerInvariant() switch
    {
        "sgsr2_gpu" => "Snapdragon SGSR 2 · GPU",
        "fsr3_gpu" => "FSR 3 · GPU",
        "fsr4_0_npu" => "FSR 4.0 · NPU",
        "fsr4_1_lite_gpu" => "FSR 4.1 Lite · GPU",
        "fsr4_1_full_gpu" => "FSR 4.1 Full · GPU",
        "fsr4_1_lite_npu" => "FSR 4.1 Lite · NPU",
        "fsr4_1_full_npu" => "FSR 4.1 Full · NPU",
        "auto" => "Auto",
        "off" => "Aus",
        null or "" => "—",
        _ => id
    };

    public static string Scaling(Upscaling s, string? display, string? container, int frames, bool final)
    {
        static string Percent(double? v) => v == null ? "—" : $"{v:0.##} %";
        static string Time(double? v) => v == null ? "—" : $"{v:0.###} ms";
        string Resolution(string? value) => s is { Active: true, Stale: false } && value != null ? value : "nicht gemeldet";
        string age = s.AgeMs is long ms ? $" · {ms / 1000d:0.0} s alt" : "";
        return new StringBuilder()
            .AppendLine(final ? "Ergebnis · Letzter Messpunkt" : "NeuralScale · Letzter Messpunkt")
            .AppendLine(ScalingState(s) + age).AppendLine()
            .AppendLine($"Gewählt: {BackendName(s.SelectedBackend)} · Schärfe {Percent(s.SelectedSharpnessPercent)}")
            .AppendLine($"Steuerung: {BackendName(s.ControlBackend)} · Schärfe {Percent(s.ControlSharpnessPercent)}")
            .AppendLine($"Aktives Backend: {(s.Active == true ? s.Backend : null) ?? "—"}")
            .AppendLine($"Prozessor: {s.Processor ?? "—"} · Schärfe {Percent(s.SharpnessPercent)}")
            .AppendLine("Vor Upscaler → Ausgabe (NeuralScale)")
            .AppendLine($"{Resolution(s.RenderResolution)} → {Resolution(s.OutputResolution)}")
            .AppendLine($"Container: {container ?? "—"}")
            .AppendLine($"Display bei Start: {display ?? "—"}").AppendLine()
            .AppendLine($"GPU: {Time(s.GpuMs)} · NPU / HTP: {Time(s.HtpMs)}")
            .AppendLine($"Upscaling-Aufrufe: {s.Dispatches?.ToString("N0") ?? "—"}")
            .AppendLine($"Präsentierte Frames (SurfaceFlinger): {(frames > 0 ? frames.ToString("N0") : "—")}")
            .AppendLine("Aufrufe sind keine gezählten Spielbilder.")
            .AppendLine("—  Keine Angabe der Quelle.").ToString();
    }

    public static string Container(ContainerSnapshot? snapshot)
    {
        var b = new StringBuilder();
        void Fields(IReadOnlyDictionary<string, string> fields)
        {
            string Get(string name) => fields.GetValueOrDefault(name, "—");
            string Option(string name) => Get("extraData.neuralscale" + name);
            string sync = Option("Sync") switch { "async" => "Asynchron", "sync" => "Synchron", var value => value };
            string spoof = Option("Spoof") switch { "off" => "Aus", "on" => "Ein", var value => value };
            string power = Option("Power") switch { "turbo" => "Turbo", var value => value };
            string ultra = Option("UltraPerf") switch { "0" => "Aus", "1" => "Ein", _ => "—" };
            string sharp = Option("Sharpness") switch { "—" => "—", var value => value + " %" };
            b.AppendLine($"Upscaler: {BackendName(Option("Backend"))}")
                .AppendLine($"Schärfe: {sharp} · NPU-Sync: {sync} · Spoof: {spoof}")
                .AppendLine($"NPU-Profil: {power} · NPU Ultra Performance: {ultra}")
                .AppendLine($"Auflösung: {Get("screenSize")} · Anzeigeserver: {Get("displayServer")}")
                .AppendLine($"Wine: {Get("wineVersion")}")
                .AppendLine($"Emulator: {Get("emulator")} · FEX-Version: {Get("fexcoreVersion")}")
                .AppendLine($"FEX-Preset: {Get("fexcorePreset")}")
                .AppendLine($"Treiber: {Get("graphicsDriverConfig.version")}")
                .AppendLine($"Treiber · maxDeviceMemory: {Get("graphicsDriverConfig.maxDeviceMemory")}")
                .AppendLine($"DX-Wrapper: {Get("dxwrapper")} · {Get("dxwrapperConfig.version")}")
                .AppendLine($"Wrapper · maxDeviceMemory: {Get("dxwrapperConfig.maxDeviceMemory")}");
        }
        if (snapshot == null) b.AppendLine("GameNative bei Start · unbekannt");
        else
        {
            b.AppendLine(snapshot.Source).AppendLine("ID: " + snapshot.Id);
            Fields(snapshot.Settings);
            string limit = snapshot.Settings.GetValueOrDefault("MESA_SHADER_CACHE_MAX_SIZE", "—");
            string used = snapshot.MesaCacheKiB is long kib
                ? (kib / 1024m).ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + " MiB" : "—";
            b.AppendLine($"Mesa-Cache: {limit} · Belegt: {used}");
        }
        return b.ToString();
    }
}