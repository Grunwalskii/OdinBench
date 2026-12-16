using System.Globalization;
using System.Text.Json;
using OdinBench;

internal static class Tests
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "OdinBenchTests-" + Guid.NewGuid());

    private static bool OfflineArguments(string[] args) => args is [] or ["--demo" or "--demo-check"];

    [STAThread]
    private static void Main(string[] args)
    {
        AppContext.SetData("OdinBench.TestDevice", "TEST-DEVICE-01");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        if (!OfflineArguments(args)) { Console.WriteLine("Nur Offline-Tests möglich."); Environment.ExitCode = 2; return; }
        if (args is ["--demo" or "--demo-check"])
        {
            var fake = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../CaptureTests/bin/Release/net8.0"));
            Check(File.Exists(Path.Combine(fake, "adb.exe")), "Build CaptureTests -c Release first");
            Environment.SetEnvironmentVariable("PATH", fake); // Never fall through to platform-tools.
            var mode = Environment.GetEnvironmentVariable("ODIN_FAKE");
            Check(mode is "bg3" or "sensors", "Set ODIN_FAKE=bg3 or sensors");
            if (args[0] == "--demo")
            {
                Application.SetHighDpiMode(HighDpiMode.SystemAware);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(Root, CaptureSession.RunAsync) { Text = "OdinBench · Offline-Demo" });
                return;
            }
            try
            {
                using var stop = new CancellationTokenSource(5000);
                using var log = new RunLog(Root);
                int count = 0;
                CaptureSession.RunAsync(s =>
                {
                    var live = log.Append(s);
                    if (++count < 3) return;
                    Check(live.Source == (mode == "bg3" ? "GameNative" : "Sensors") && live.Memory.MaxRssKiB == 6291456 && s.ThermalStatus == 5,
                        "Demo source, RSS and thermal");
                    Check(s.CpuMHz == 3200.5 && s.CpuCoreMHz is [1804.8, 1804.8, 1804.8, 1804.8, 1804.8, 1804.8, 3200.5, 3200.5],
                        "Demo clocks by policy");
                    stop.Cancel();
                }, stop.Token).GetAwaiter().GetResult();
                Check(count == 3 && log.Finish("Stopp", false), "Demo cancelled and SF incomplete");
                Console.WriteLine("PASS isolated demo: " + mode);
            }
            finally { CleanTestRoot(); }
            return;
        }
        Directory.CreateDirectory(Root);
        try
        {
            Snapshot().GetAwaiter().GetResult();
            ScalingLabels();
            ScalingSignals();
            ScalingSafety();
            ScalingReader().GetAwaiter().GetResult();
            ExportSettings();
            Usage();
            Fallback();
            Memory();
            RollingRing();
            WindowLifecycle();
            PacingReadout();
            ManualSnapshots();
            PartialRun();
            Summary();
            BrokenOverlap();
        }
        finally { CleanTestRoot(); }
    }

    private static void CleanTestRoot()
    {
        // Windows can briefly retain handles after the last UI/file operation.
        for (int attempt = 0; Directory.Exists(Root); attempt++)
        {
            try { Directory.Delete(Root, true); break; }
            catch (IOException) when (attempt < 5) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(100); }
        }
    }

    private static Sample Ring(params long[] ms) => new("Test.exe (42)", "SurfaceView", ms.Select(t => t * 1_000_000).ToArray(),
        135, null, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 2);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private const string Config = """
        CUSTOM_GAME_123456789
        {"executablePath":"Baldurs Gate 3/bin/bg3_dx11.exe","screenSize":"1920x1080","wineVersion":"proton-11.0-3-arm64ec-2",
         "extraData":{"neuralscaleBackend":"Auto","neuralscaleSharpness":"85","neuralscaleSync":"async",
         "neuralscaleSpoof":"off","neuralscalePower":"turbo","neuralscaleUltraPerf":"0","private":"secret"},
         "emulator":"FEXCore","fexcoreVersion":"2611-gn-13","fexcorePreset":"EXTREME","dxwrapper":"dxvk",
         "graphicsDriverConfig":"version=Turnip Adreno Driver T31v2 (@Mr_Purple_666),maxDeviceMemory=0,token=secret",
         "dxwrapperConfig":"version=2.6.2-1-gplasync-0,framerate=0,maxDeviceMemory=0,async=1","displayServer":"gamescope","envVars":"secret"}
        """;

    private static async Task Snapshot()
    {
        const string trusted = "TEST-DEVICE-01", exe = "BG3_DX11.EXE";
        Check(DeviceBinding.Validate(" TEST-DEVICE-01\n") == trusted &&
              new[] { "", "bad serial", "-s", "first\nsecond", "id;cmd" }.All(s => DeviceBinding.Validate(s) == ""),
              "Only one explicit USB serial is accepted");
        int calls = 0;
        Check(!OfflineArguments(["--check-bg3"]) && !OfflineArguments(["--demo", "--check-bg3"]),
            "Tests must never access the real helper, even on an explicit argument");
        var start = ContainerReader.StartInfo(); // inspect only, never execute
        Check(!ContainerReader.StartInfo(settingsOnly: true).ArgumentList.Last().Contains("du -sk"), "No scan on manual snapshot");
        var script = start.ArgumentList.Last();
        Check(script.Contains("readlink /proc/self/fd/0 <&3") && script.Contains("readlink -f xuser"), "Verify the open descriptor and active target");
        Check(!start.UseShellExecute && start.FileName == "python" && start.Environment["ODIN_SERIAL"] == trusted
            && start.ArgumentList.Count == 2 && start.ArgumentList[0].EndsWith(Path.Combine("OdinRoot", "odin-root.py"))
            && script.Contains("readlink xuser") && script.Contains("-L") && script.Contains("-f") && script.Contains("/proc/self/fd/3")
            && !script.Contains(exe, StringComparison.OrdinalIgnoreCase), "Fixed, pinned and confined read");
        string data = Config;
        var reader = new ContainerReader((serial, token) => {
            Check(serial == trusted && token.CanBeCanceled, "Bounded and pinned");
            calls++;
            return Task.FromResult(data);
        });
        Check(await reader.ReadAsync("SECRET-1", exe, default) == null && calls == 0, "Never read untrusted serial");
        Check(await reader.ReadAsync(trusted, exe, new CancellationToken(true)) == null && calls == 0, "Cancelled before launch");
        var snapshot = await reader.ReadAsync(trusted, exe, default);
        Check(snapshot is { Id: "CUSTOM_GAME_123456789" } && calls == 1, "Active BG3 ID and basename");
        Check(snapshot!.Settings.GetValueOrDefault("extraData.neuralscaleBackend") == "Auto"
            && snapshot.Settings.GetValueOrDefault("extraData.neuralscaleSharpness") == "85", "Keep chosen Auto and sharpness");
        foreach (var (key, value) in new[] { ("Sync", "async"), ("Spoof", "off"), ("Power", "turbo"), ("UltraPerf", "0") })
            Check(snapshot.Settings.GetValueOrDefault("extraData.neuralscale" + key) == value, "Raw NeuralScale " + key);
        using var malformed = JsonDocument.Parse("""
            {"screenSize":"1920x1080","extraData":{"neuralscaleSync":"bad/path","neuralscaleSpoof":"bad=token",
            "neuralscalePower":"bad value","neuralscaleUltraPerf":"2","neuralscaleOther":"secret"}}
            """);
        Check(ContainerExport.Parse(malformed.RootElement, active: true).Settings.Count == 1, "Reject unsafe NeuralScale fields");
        var safe = JsonSerializer.Serialize(snapshot);
        Check(safe.Contains("T31v2") && safe.Contains("gplasync") && !safe.Contains("secret") && !safe.Contains("executablePath") && !safe.Contains("framerate"), "Allowlist only");
        Check(await reader.ReadAsync(trusted, "bg3.exe", default) == null, "Reject stale executable");
        const string mesaKey = "MESA_SHADER_CACHE_MAX_SIZE";
        foreach (string value in new[] { "512M", "2048M", "512", "002g" })
        {
            data = Config.Replace("\"envVars\":\"secret\"", $"\"envVars\":\"TOKEN=secret {mesaKey}={value} OTHER=secret\"");
            var mesa = await reader.ReadAsync(trusted, exe, default);
            Check(DashboardText.Container(mesa).Contains($"Mesa-Cache: {value} · Belegt: —"), "Exact saved Mesa limit: " + value);
            Check(!JsonSerializer.Serialize(mesa).Contains("secret"), "No other env values");
        }
        foreach (string env in new[] { $"\"X{mesaKey}=512M {mesaKey}_BAD=1G\"", $"\"{mesaKey}=512M;secret\"", $"\"{mesaKey}=secret\"",
            $"\"{mesaKey}=\"", $"{{\"{mesaKey}\":\"512M\"}}", "null" })
        {
            data = Config.Replace("\"envVars\":\"secret\"", "\"envVars\":" + env);
            var mesa = await reader.ReadAsync(trusted, exe, default);
            Check(DashboardText.Container(mesa).Contains("Mesa-Cache: — · Belegt: —") && !JsonSerializer.Serialize(mesa).Contains("secret"),
                "Reject unsafe or non-string env");
        }
        foreach (var (kib, expected) in new[] { ("186030", "181,67 MiB"), ("0", "0,00 MiB"), ("-", "—"),
            ("-1", "—"), ("1secret", "—"), ("123456789012345678901", "—") })
        {
            data = Config.Replace("123456789", $"123456789\n@mesa {kib}");
            var mesa = await reader.ReadAsync(trusted, exe, default);
            Check(DashboardText.Container(mesa).Contains("Mesa-Cache: — · Belegt: " + expected + Environment.NewLine),
                "Independent Mesa usage: " + kib);
            Check(mesa!.Settings.SequenceEqual(snapshot.Settings), "Usage is not a setting");
        }
        Check(script.Contains("du -sk") && script.Contains("mesa_shader_cache mesa_shader_cache_db")
            && script.Contains("! -L .cache") && script.IndexOf("du -sk") > script.IndexOf("readlink /proc/self/fd/0")
            && script.IndexOf("du -sk") < script.LastIndexOf("readlink"), "Fixed Mesa directories in validated active read");
        using var cancel = new CancellationTokenSource();
        var blocked = new ContainerReader(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return ""; });
        var pending = blocked.ReadAsync(trusted, exe, cancel.Token);
        cancel.Cancel();
        Check(await pending.WaitAsync(TimeSpan.FromSeconds(1)) == null, "Cancel in flight");
        foreach (var bad in new[] { "", "bad", "123\n{}", Config.Replace("CUSTOM_GAME_123456789", "../123"),
            Config.Replace("executablePath", "other"), Config.Replace("bg3_dx11.exe", "otherbg3_dx11.exe"), Config + new string(' ', 300000) })
        {
            data = bad;
            Check(await reader.ReadAsync(trusted, exe, default) == null, "Malformed or oversized = unknown");
        }
        foreach (var error in new Exception[] { new IOException("secret"), new OperationCanceledException(), new TimeoutException() })
            Check(await new ContainerReader((_, _) => throw error).ReadAsync(trusted, exe, default) == null, "Optional reader failure");
        Console.WriteLine("PASS one-shot identity / rejection / allowlist / cancellation / failure");
    }

    private const long Now = 1797383252853;
    private const string ActiveGpu = """
        @ctrl
        enabled=1
        backend=fsr3_gpu
        npu_sync=0
        sharpness=0.85
        fps_limit=0
        @status
        layer=1
        driver=Wrapper(secret)
        ahb=zc
        npu_state=standby
        engine=fsr3
        backend=fsr3_gpu
        backend_tag=FSR3.1-GPU
        npu_sync=async
        sharpness=0.85
        enabled=1
        active=1
        npu=0
        api=Vulkan
        quality=Auto
        render=1280x720
        output=1920x1080
        preset=perf
        gpu_us=1150
        htp_us=0
        dispatches=42
        reason=ok
        ts_ms=1797383252853
        @clock
        1797383252873000000
        """;

    private static void ScalingLabels()
    {
        foreach (var (id, label) in new[] {
            ("sgsr2_gpu", "Snapdragon SGSR 2 · GPU"), ("fsr3_gpu", "FSR 3 · GPU"), ("fsr4_0_npu", "FSR 4.0 · NPU"),
            ("fsr4_1_lite_gpu", "FSR 4.1 Lite · GPU"), ("fsr4_1_full_gpu", "FSR 4.1 Full · GPU"),
            ("fsr4_1_lite_npu", "FSR 4.1 Lite · NPU"), ("fsr4_1_full_npu", "FSR 4.1 Full · NPU"),
            ("auto", "Auto"), ("off", "Aus"), ("Future_2", "Future_2"), (null, "—") })
        {
            var text = DashboardText.Scaling(new() { SelectedBackend = id, ControlBackend = id }, null, null, 0, false);
            Check(text.Contains("Gewählt: " + label) && text.Contains("Steuerung: " + label)
                && text.Contains("Aktives Backend: —") && text.Contains("Unbekannt"), "Selection is not activity: " + label);
        }
        var absent = DashboardText.Container(new("test", new Dictionary<string, string>()));
        foreach (var label in new[] { "Upscaler", "Schärfe", "NPU-Sync", "Spoof", "NPU-Profil", "Ultra Performance" })
            Check(absent.Contains(label + ": —"), "No implied default: " + label);
        Console.WriteLine("PASS friendly scaling selection / control / unknown activity");
    }

    private static void ScalingSignals()
    {
        var gpu = NeuralScale.Parse(ActiveGpu).At(Now - 100, Now + 300);
        Check(gpu is { State: "active", Active: true, Processor: "GPU", Backend: "fsr3_gpu", BackendTag: "FSR3.1-GPU",
            RenderResolution: "1280x720", OutputResolution: "1920x1080", GpuMs: 1.15, HtpMs: 0,
            Dispatches: 42, SharpnessPercent: 85, AgeMs: 300, ControlBackend: "fsr3_gpu" }
            && !JsonSerializer.Serialize(gpu).Contains("secret"), "Actual GPU and µs conversion, not npu_state");
        var text = DashboardText.Scaling(gpu, "2560x1440", "720x480", 0, false);
        Check(text.Contains("Vor Upscaler → Ausgabe (NeuralScale)" + Environment.NewLine + "1280x720 → 1920x1080"),
            "Label the actual NeuralScale input and output");
        var zero = NeuralScale.Parse(ActiveGpu.Replace("1280x720", "0x0")).At(Now, Now);
        var missing = DashboardText.Scaling(zero, "2560x1440", "720x480", 0, false);
        Check(missing.Contains("nicht gemeldet → 1920x1080"), "No render estimate from output, display or container");
        var npu = NeuralScale.Parse(ActiveGpu.Replace("npu=0", "npu=1").Replace("fsr3_gpu", "qnn_npu")
            .Replace("FSR3.1-GPU", "QNN-HTP").Replace("htp_us=0", "htp_us=2004")).At(Now, Now + 200);
        Check(npu is { Active: true, Processor: "NPU / HTP", HtpMs: 2.004, GpuMs: 1.15 }, "Both processing times, NPU backend");
        Console.WriteLine("PASS active GPU / NPU / times / resolution / safe payload");
    }

    private static void ScalingSafety()
    {
        string standby = ActiveGpu.Replace("active=1", "active=0").Replace("reason=ok", "reason=standby")
            .Replace("1280x720", "0x0").Replace("1920x1080", "0x0").Replace("dispatches=42", "dispatches=0")
            .Replace("gpu_us=1150", "gpu_us=0").Replace("api=Vulkan", "api=None");
        Check(NeuralScale.Parse(standby).At(Now, Now + 300) is { State: "standby", Active: false, Processor: null,
            RenderResolution: null, OutputResolution: null, Dispatches: 0, GpuMs: 0 }, "Standby without invented native resolution");
        Check(NeuralScale.Parse(standby).At(Now + 100000, Now + 120000) is { State: "standby", Stale: true,
            Active: null, AgeMs: 120000 }, "Historical standby remains visible, never current");
        Check(NeuralScale.Parse(standby.Replace("enabled=1", "enabled=0")).At(Now, Now) is
            { State: "disabled", Active: false }, "Explicit disabled, not missing");
        foreach (var (first, now) in new[] { (Now + 1, Now + 100), (Now, Now + 5001) })
            Check(NeuralScale.Parse(ActiveGpu).At(first, now) is { Stale: true, Active: null, Processor: null,
                Backend: null, Dispatches: null, RenderResolution: null }, "Reject previous session and age cached activity");
        foreach (var bad in new[] { "", "bad", ActiveGpu + new string(' ', 10000), ActiveGpu.Replace("active=1", "active=not"),
            ActiveGpu.Replace("ts_ms=1797383252853", "ts_ms=1797383259853"), ActiveGpu.Replace("ts_ms=", "other="),
            ActiveGpu.Replace("active=1", "active=0\nactive=1"), ActiveGpu.Replace("@clock", "clock"),
            ActiveGpu.Replace("layer=1", "layer=broken"), ActiveGpu.Replace("layer=1", "other=1"),
            ActiveGpu.Replace("enabled=1", "enabled=0"), ActiveGpu.Replace("1797383252873000000", "no-clock") })
            Check(NeuralScale.Parse(bad).At(Now, Now + 300).Active != true, "No false activity");
        Check(NeuralScale.Parse("@ctrl\nenabled=1\n@status\n@clock\n1797383252873000000").At(Now, Now) is
            { State: "unknown", Active: null }, "Control enabled alone does not prove activity");
        Check(NeuralScale.Parse(ActiveGpu.Replace("gpu_us=1150", "gpu_us=-1").Replace("dispatches=42", "dispatches=x")
            .Replace("sharpness=0.85", "sharpness=NaN")).At(Now, Now) is { GpuMs: null, Dispatches: null, SharpnessPercent: null }, "Bad optional numbers");
        var old = NeuralScale.Parse(standby).At(Now + 100000, Now + 120000);
        var formatted = DashboardText.Scaling(old, "1920x1080", "720x480", 0, false);
        Check(formatted.Contains("Zuletzt Standby · veraltet") && formatted.Contains("120,0 s alt")
            && formatted.Contains("nicht gemeldet → nicht gemeldet") && !formatted.Contains("Aktiv ·"), "Stale standby label, no misleading render size");
        var idle = NeuralScale.Parse(ActiveGpu.Replace("active=1", "active=0").Replace("reason=ok", "reason=standby")).At(Now, Now);
        var idleText = DashboardText.Scaling(idle, "2560x1440", "720x480", 0, false);
        Check(idleText.Contains("nicht gemeldet → nicht gemeldet") && !idleText.Contains("1280x720"), "Ignore leftover standby dimensions");
        Check(NeuralScale.Parse(standby.Replace("enabled=1", "enabled=0")).At(Now, Now + 8000) is
            { State: "disabled", Active: false, Stale: true }, "Current ctrl explicitly off despite old status");
        Console.WriteLine("PASS stale / standby / disabled / partial / malformed / session fence");
    }

    private static async Task ScalingReader()
    {
        var start = ContainerReader.StartInfo(scaling: true); // inspect only
        string script = start.ArgumentList.Last();
        Check(start.Environment["ODIN_SERIAL"] == "TEST-DEVICE-01" && start.ArgumentList.Count == 2 && !start.UseShellExecute
            && script.Contains("app.gamenative/files/neuralscale") && script.Contains("ctrl status") && !script.Contains("xuser")
            && script.Contains("-L") && script.Contains("-f") && script.Contains("readlink /proc/self/fd/0 <&3")
            && script.Contains("head -c 4097") && script.Contains("date +%s%N"), "Fixed bounded descriptor-checked telemetry");
        int calls = 0;
        using var stop = new CancellationTokenSource(5000);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cancelled = false;
        var monitor = new ScalingMonitor(async token =>
        {
            if (++calls == 1) return ActiveGpu;
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { cancelled = token.IsCancellationRequested; }
            return "";
        });
        var game = new ContainerSnapshot("123", new Dictionary<string, string>());
        await monitor.RunAsync("other", game, stop.Token);
        await monitor.RunAsync("TEST-DEVICE-01", null, stop.Token);
        Check(calls == 0, "Require pinned device and matched game");
        var running = monitor.RunAsync("TEST-DEVICE-01", game, stop.Token);
        await Task.Delay(50);
        Check(calls == 1 && monitor.Latest.At(Now, Now + 300).Active == true, "Read once, reuse immutable cache");
        await started.Task.WaitAsync(stop.Token);
        stop.Cancel();
        await running.WaitAsync(TimeSpan.FromSeconds(1));
        Check(calls == 2 && cancelled, "Cancel in flight, no overlap");
        using var brief = new CancellationTokenSource(150);
        var offline = new ScalingMonitor(_ => throw new IOException("secret"));
        await offline.RunAsync("TEST-DEVICE-01", game, brief.Token);
        Check(offline.Latest.At(Now, Now).State == "unknown", "Missing service isolated");
        Console.WriteLine("PASS pinned poll / optional service / cache / cancellation");
    }

    private static void ExportSettings()
    {
        var path = Path.Combine(Root, "secret-file.json");
        File.WriteAllText(path, """
            {"wine":{"screenSize":"1280x720","wineVersion":"Wine-10","emulator":"FEX",
             "fexcoreVersion":"2508","fexcorePreset":"CUSTOM-1","dxwrapper":"DXVK","displayServer":"X11",
             "graphicsDriverConfig":"vulkanVersion=1.3,version=Turnip Gen8 V37,maxDeviceMemory=4096,token=secret",
             "dxwrapperConfig":{"version":"2.6","maxDeviceMemory":2048,"path":"secret"},"envVars":"secret"}}
            """);
        var settings = ContainerExport.Load(path);
        using var run = new RunLog(Root, settings);
        run.Append(Ring(1));
        run.Finish("Stopp", false);
        var saved = ReadSummary(run.Folder).GetProperty("containerExport");
        Check(saved.GetProperty("source").GetString() == "Export (nicht live)" && !saved.GetRawText().Contains("secret"), "No raw data or filename");
        foreach (var value in new[] { "1280x720", "Wine-10", "FEX", "2508", "CUSTOM-1", "DXVK", "X11", "Turnip Gen8 V37", "4096", "2.6", "2048" })
            Check(saved.GetRawText().Contains(value) && settings.Description.Contains(value), "Missing: " + value);
        File.WriteAllText(path, """{"emulator":"FEX","wineVersion":"/secret","displayServer":"token=secret","dxwrapperConfig":"version=2.3,password=secret"}""");
        var flat = ContainerExport.Load(path).Description;
        Check(flat.Contains("FEX") && flat.Contains("2.3") && !flat.Contains("secret"), "Safe flat export");
        const string driver = "Turnip Adreno Driver T30 (@Mr_Purple_666)";
        File.WriteAllText(path, JsonSerializer.Serialize(new { graphicsDriverConfig = "version=" + driver, wineVersion = "user@example.org", emulator = "FEX" }));
        var tagged = ContainerExport.Load(path);
        Check(tagged.Description.Contains(driver) && tagged.Settings["graphicsDriverConfig.version"] == driver
            && !tagged.Settings.ContainsKey("wineVersion"), "Allow @ only in driver versions");
        Console.WriteLine("PASS local settings / provenance / safe fields");
    }

    private static Sample MemorySample() => Ring() with
    {
        MemTotalKiB = 16777216, MemFreeKiB = 2097152, CachedKiB = 4194304, ShmemKiB = 262144,
        AvailableKiB = 5242880, RssKiB = 6291456, VmSwapKiB = 524288, GpuBytes = 3221225472,
        SwapTotalKiB = 8388608, ZramUsedKiB = 2097152, ZramTotalKiB = 8388608, ZramPhysicalBytes = 1073741824
    };

    private static void Memory()
    {
        using var run = new RunLog(Root);
        var s = MemorySample();
        run.Append(s);
        run.Append(s with { MemFreeKiB = 3145728, AvailableKiB = 4194304, RssKiB = null, GpuBytes = 50,
            ZramUsedKiB = 1, ZramPhysicalBytes = null });
        run.Finish("Stopp", false);
        Check(ReadSummary(run.Folder).TryGetProperty("memory", out var m), "Memory summary missing");
        foreach (var (key, value) in new Dictionary<string, long> {
            ["minAvailableKiB"] = 4194304, ["maxSystemUsedKiB"] = 14680064, ["maxHudUsedKiB"] = 10485760,
            ["maxRssKiB"] = 6291456, ["maxVmSwapKiB"] = 524288, ["maxGpuBytes"] = 3221225472,
            ["maxZramUsedKiB"] = 2097152, ["maxZramPhysicalBytes"] = 1073741824 })
            Check(m.GetProperty(key).GetInt64() == value, key);
        using var empty = new RunLog(Root);
        empty.Append(Ring() with { AvailableKiB = null, RssKiB = null, GpuBytes = null, VmSwapKiB = null });
        empty.Finish("Stopp", false);
        Check(ReadSummary(empty.Folder).GetProperty("memory").EnumerateObject().All(p => p.Value.ValueKind == JsonValueKind.Null), "Missing memory is not zero");
        Console.WriteLine("PASS memory minimum / peaks / unknown");
    }

    private static void Fallback()
    {
        using var run = new RunLog(Root);
        var sample = Ring() with { ThermalStatus = 5, GameNative = new(100, 31.05, 49.6) };
        var firstWindow = run.Append(sample);
        Check(firstWindow is { FrameCount: 0, Fps: 31.05, MaxFrameMs: 49.6 }, "BG3 current GameNative window");
        var text = DashboardText.Performance(firstWindow.Details, true);
        Check(text.Contains("keine exakten Lows") && !text.Contains("1 % Low") && !text.Contains("P99") && !text.Contains("200 ms"), "No fake lows in pure window mode");
        Check(run.Append(sample).Fps == null, "Duplicate window is not live");
        var last = run.Append(sample with { GameNative = new(600, 33.05, null, 33.27, 33.57) });
        Check(last.Details.Windows is { WindowCount: 2, WindowMaxMs: 49.6, LastP50Ms: 33.27, LastP95Ms: 33.57 } w
            && Math.Abs(w.MedianFps - 32.05) < .001 && last.Details.Low1Fps == null && last.Details.LongestIntervals.Length == 0,
            "No invented frames; live median and latest P50/P95");
        Check(run.Append(Ring()) is { Fps: null, MaxFrameMs: null }, "No stale window");
        Check(run.Finish("Stopp", false), "No SF coverage");
        var result = ReadSummary(run.Folder);
        var gn = result.GetProperty("gameNative");
        Check(gn.GetProperty("lastP50Ms").GetDouble() == 33.27 && gn.GetProperty("lastP95Ms").GetDouble() == 33.57, "Last native percentiles survive sensor-only tail");
        Check(gn.GetProperty("approximate").GetBoolean() && gn.GetProperty("windowCount").GetInt32() == 2
            && Math.Abs(gn.GetProperty("medianFps").GetDouble() - 32.05) < .001 && gn.GetProperty("windowMaxMs").GetDouble() == 49.6,
            "Approximate windows separately");
        Check(result.GetProperty("frameCount").GetInt32() == 0 && result.GetProperty("intervalCount").GetInt32() == 0
            && new[] { "fps", "low1Fps", "p99Ms", "maxFrameMs" }.All(k => result.GetProperty(k).ValueKind == JsonValueKind.Null), "No synthetic SF");
        var rows = File.ReadLines(Path.Combine(run.Folder, "samples.jsonl")).Select(l => JsonSerializer.Deserialize<JsonElement>(l)).ToArray();
        Check(rows.Length == 4 && rows[0].GetProperty("thermalStatus").GetInt32() == 5 && rows[0].GetProperty("source").GetString() == "GameNative"
            && rows[0].GetProperty("gameNative").GetProperty("timestampMs").GetInt64() == 100 && rows[1].GetProperty("source").GetString() == "Sensors"
            && rows[3].GetProperty("availableKiB").GetInt32() == 135, "Provenance and sensors on every poll");
        Console.WriteLine("PASS GameNative windows / sensors / thermal 5");
    }

    private static void Usage()
    {
        using var run = new RunLog(Root);
        var baseline = Ring(10) with { Layer = "gndrm-scanout#2835", CpuUsagePercent = 0, GpuUsagePercent = 100 };
        run.Append(baseline);
        var live = run.Append(baseline with { PresentNs = Ring(10, 43, 76).PresentNs, GameNative = new(101, 28.9, 41.75),
            CpuUsagePercent = 44, GpuUsagePercent = 99 });
        run.Append(Ring());
        run.Finish("Stopp", false);
        var row = JsonSerializer.Deserialize<JsonElement>(File.ReadLines(Path.Combine(run.Folder, "samples.jsonl")).ElementAt(1));
        Check(live.Source == "SurfaceFlinger" && row.GetProperty("layer").GetString() == "gndrm-scanout#2835"
            && row.GetProperty("gameNative").ValueKind == JsonValueKind.Null && row.GetProperty("cpuUsagePercent").GetDouble() == 44
            && row.GetProperty("gpuUsagePercent").GetDouble() == 99, "SurfaceFlinger wins without losing system load");
        var summary = ReadSummary(run.Folder);
        Check(summary.TryGetProperty("avgCpuUsagePercent", out var avg) && avg.GetDouble() == 22
            && summary.GetProperty("maxCpuUsagePercent").GetDouble() == 44 && summary.GetProperty("avgGpuUsagePercent").GetDouble() == 99.5
            && summary.GetProperty("maxGpuUsagePercent").GetDouble() == 100, "Utilization summary includes zero but not missing samples");
        using var empty = new RunLog(Root);
        empty.Append(Ring());
        empty.Finish("Stopp", false);
        var absent = ReadSummary(empty.Folder);
        foreach (var key in new[] { "avgCpuUsagePercent", "maxCpuUsagePercent", "avgGpuUsagePercent", "maxGpuUsagePercent" })
            Check(absent.GetProperty(key).ValueKind == JsonValueKind.Null, "Unknown " + key);
        Console.WriteLine("PASS utilization / JSONL / summary");
    }

    private static void BrokenOverlap()
    {
        using var run = new RunLog(Root);
        run.Append(Ring(100));
        run.Append(Ring(100, 200, 220));
        run.Append(Ring(4000, 4010));
        run.Append(Ring());
        var baseline = run.Append(Ring(4010, 5500, 5520));
        Check(baseline is { FrameCount: 4, Fps: null, MaxFrameMs: null }, "Recovery discards entire baseline and stale statistics");
        var live = run.Append(Ring(5520, 5530, 5550));
        Check(live.FrameCount == 6 && live.MaxFrameMs == 20 && Math.Abs(live.Fps!.Value - 3000d / 50) < .001, "Never bridge lost ring overlap");
        Check(run.Finish("Stopp", false), "Gaps must set incomplete");
        var result = ReadSummary(run.Folder);
        Check(result.GetProperty("incomplete").GetBoolean() && result.GetProperty("gapCount").GetInt32() == 2, "Gaps in summary");
        var flags = File.ReadLines(Path.Combine(run.Folder, "samples.jsonl"))
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line).GetProperty("gap").GetBoolean());
        Check(flags.SequenceEqual(new[] { false, false, true, true, false, false }), "Gap markers");
        using var frozen = new RunLog(Root);
        frozen.Append(Ring(1));
        frozen.Append(Ring(1, 10, 20));
        Check(frozen.Append(Ring(10, 20)).Fps == null, "Stationary ring hides stale FPS");
        Check(frozen.Append(Ring(10, 20) with { GameNative = new(1234, 30, null) }).Fps == 30, "Frozen ring falls back");
        Check(frozen.Append(Ring(20, 3020) with { GameNative = new(1734, 60, null) }) is { Source: "SurfaceFlinger", MaxFrameMs: 3000 }, "Overlap proves genuine long frame");
        Check(frozen.Finish("Stopp", false), "Fallback coverage marked");
        Console.WriteLine("PASS lost overlap / empty ring / frozen ring / recovery");
    }

    private static JsonElement ReadSummary(string folder) =>
        JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(folder, "summary.json")));

    private static void Summary()
    {
        using var run = new RunLog(Root);
        run.Append(Ring(1));
        long time = 2;
        run.Append(Ring(1, time));
        for (int i = 1; i <= 1001; i++)
        {
            var d = run.Append(Ring(time, time += i)).Details;
            Check(d.P99Ms == i - i / 100 && d.P99_9Ms == i - i / 1000 && d.MaxFrameMs == i, "Live nearest ranks");
            Check(d.Low1Fps == 1000d / (i - (i - 1) / 100 / 2d) && d.Low0_1Fps == 1000d / (i - (i - 1) / 1000 / 2d), "Live lows");
            Check(d.Over50Ms == Math.Max(0, i - 50) && d.Over100Ms == Math.Max(0, i - 100) && d.Over200Ms == Math.Max(0, i - 200), "Live strict counts");
            Check(d.LongestIntervals.Length == Math.Min(20, i) && d.LongestIntervals[0].RelativeMs == time - 2, "Top 20 since first accepted present");
        }
        Check(!run.Finish("Stopp", false), "Complete run");
        var result = ReadSummary(run.Folder);
        double Value(string name) => result.GetProperty(name).GetDouble();
        Check(result.GetProperty("game").GetString() == "Test.exe (42)" && result.GetProperty("endReason").GetString() == "Stopp", "Metadata");
        Check(result.GetProperty("endedUtc").GetDateTimeOffset() >= result.GetProperty("startedUtc").GetDateTimeOffset(), "UTC times");
        Check(Value("frameCount") == 1002 && Value("intervalCount") == 1001 && Value("fps") == 1000d / 501, "Interval-based FPS");
        Check(Value("p99Ms") == 991 && Value("p99_9Ms") == 1000 && Value("maxFrameMs") == 1001, "Nearest rank");
        Check(Value("low1Fps") == 1000d / 996 && Value("low0_1Fps") == 1000d / 1000.5, "Slowest ceiling subset");
        Check(Value("over50Ms") == 951 && Value("over100Ms") == 901 && Value("over200Ms") == 801, "Strict thresholds");
        var worst = result.GetProperty("longestIntervals");
        Check(worst.GetArrayLength() == 20 && worst[0].GetProperty("endPresentNs").GetInt64() == time * 1_000_000
            && worst[0].GetProperty("relativeMs").GetDouble() == time - 2
            && worst[19].GetProperty("durationMs").GetDouble() == 982, "Top 20 descending with device timestamps");
        Check(!result.GetProperty("smallSample").GetBoolean(), "Sufficient intervals");
        var random = new Random(42);
        var stats = new FrameStatistics();
        var values = new List<double>();
        for (int i = 1; i <= 3500; i++)
        {
            var value = random.Next(1, 200);
            values.Add(value);
            stats.Add(i * 1_000_000L, value * 1_000_000L, 0);
            stats.Add(new(i, value, null));
            if (i % 100 > 1) continue;
            var sorted = values.OrderDescending().ToArray();
            var live = stats.Snapshot();
            Check(live.Windows!.MedianFps == (sorted[i / 2] + sorted[(i - 1) / 2]) / 2 && live.P99Ms == sorted[i / 100]
                && live.P99_9Ms == sorted[i / 1000] && live.LongestIntervals.Select(x => x.DurationMs).SequenceEqual(sorted.Take(20))
                && Math.Abs(live.Low1Fps!.Value - 1000 / sorted.Take((i + 99) / 100).Average()) < 1e-8, "Mixed durations, ties and median");
        }
        Console.WriteLine("PASS summary / percentiles / lows / thresholds / top 20");
    }

    private static void PartialRun()
    {
        using var run = new RunLog(Root);
        run.Append(Ring(100));
        Check(run.Finish("Fehler", true), "Aborted run");
        var result = ReadSummary(run.Folder);
        Check(result.GetProperty("fps").ValueKind == JsonValueKind.Null && result.GetProperty("low1Fps").ValueKind == JsonValueKind.Null, "No fabricated measurements");
        Check(result.GetProperty("smallSample").GetBoolean(), "Warn on short runs");
        using var other = new RunLog(Root);
        Check(other.Folder != run.Folder && File.Exists(Path.Combine(run.Folder, "summary.json")), "Preserve earlier run");
        Console.WriteLine("PASS partial export / isolation");
    }

    private static async Task Until(Func<bool> ready)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!ready())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("UI did not respond");
            await Task.Delay(10);
        }
    }

    private static void ManualSnapshots()
    {
        string runs = Path.Combine(Root, "Manual", "Runs");
        int clicks = 0, reads = 0, recordings = 0, uiThread = Environment.CurrentManagedThreadId;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new List<SavedSnapshot>();
        bool correctTarget = false, cancelled = false;
        string config = Config;
        var reader = new ContainerReader((_, _) => {
            Interlocked.Increment(ref reads);
            return Task.FromResult(config);
        });
        async Task Record(Action<Sample> send, CancellationToken token, Action<string, string> identify)
        {
            Interlocked.Increment(ref recordings);
            identify(ContainerReader.Trusted, "bg3_dx11.exe");
            send(Ring(10, 20) with { Game = "bg3_dx11.exe (PID 6485)" });
            await Task.Delay(Timeout.Infinite, token);
        }
        async Task<SnapshotReading> Take(CancellationToken token)
        {
            int n = Interlocked.Increment(ref clicks);
            await release.Task.WaitAsync(token);
            if (n == 4) throw new InvalidOperationException("private error details");
            if (n == 6)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(4), token); }
                finally { cancelled = token.IsCancellationRequested; }
            }
            if (n == 3) return new(ContainerReader.Trusted, "bg3_dx11.exe (PID 6487)", "gndrm-scanout#2835",
                DateTimeOffset.UtcNow, 1000, 57, 57, null, null);
            return new(ContainerReader.Trusted, $"bg3_dx11.exe (PID {6484 + n})", "gndrm-scanout#2835",
                DateTimeOffset.UtcNow, 1000, n == 1 ? 60 : 56, n == 1 ? 60 : 56, n == 1 ? 40 : 45, n == 1 ? 90 : 88);
        }
        SnapshotComparison Save(string root, SnapshotReading reading, ContainerSnapshot? container)
        {
            if (clicks == 5) throw new IOException("private path");
            correctTarget = root == runs && Environment.CurrentManagedThreadId != uiThread;
            var current = new SavedSnapshot(reading, container);
            var previous = container == null ? null : saved.LastOrDefault();
            saved.Add(current);
            return new(current, previous, previous == null ? [] : ["Wrapper: DXVK → VKD3D", "Treiber: Turnip T31v2 → Turnip T32"]);
        }
        using var form = new MainForm(runs, Record, reader, takeSnapshot: Take, saveSnapshot: Save)
            { Opacity = 0, ShowInTaskbar = false };
        Exception? failure = null;
        form.Shown += async (_, _) =>
        {
            try { await Exercise(); }
            catch (Exception ex) { failure = ex; }
            finally { form.Close(); }
        };
        void Unhandled(object sender, ThreadExceptionEventArgs args) { failure = args.Exception; form.Close(); }
        Application.ThreadException += Unhandled;
        try { Application.Run(form); }
        finally { Application.ThreadException -= Unhandled; }
        if (failure != null) throw new Exception("Manual snapshots", failure);
        Check(cancelled && saved.Count == 3, "Close cancels pending snapshot without a save");
        Console.WriteLine("PASS manual snapshots / idle / busy / recording / deltas / missing / errors / layout / close");

        async Task Exercise()
        {
            Control Named(string key) => form.Controls.Find(key, true).Single();
            var manual = (Button)Named("ManualSnapshot");
            var toggle = (Button)Named("Toggle");
            Check(manual.Enabled && clicks == 0 && reads == 0, "Ready without an automatic snapshot");
            manual.PerformClick();
            manual.PerformClick();
            await Until(() => clicks > 0);
            Check(clicks == 1 && !manual.Enabled && Named("SnapshotResult").Text.Contains("…"), "Busy: only one click");
            release.SetResult();
            await Until(() => manual.Enabled);
            var result = Named("SnapshotResult");
            var changes = Named("SnapshotChanges");
            Check(clicks == 1 && reads == 1 && correctTarget && saved.Single().Container?.Id == "CUSTOM_GAME_123456789",
                "Fresh serial/exe match and one background save");
            Check(result.Text.Contains("60 FPS") && result.Text.Contains("CPU 40 %") && result.Text.Contains("GPU 90 %")
                && result.Text.Contains("bg3_dx11.exe") && changes.Text.Contains("Kein Vergleich"), "First measurement: " + result.Text);
            Check(recordings == 0 && toggle.Text == "Start" && !Directory.Exists(runs), "No ordinary run");

            var first = result.Text;
            toggle.PerformClick();
            await Until(() => Named("Snapshot").Text.Contains("T31v2") && Named("Status").Text.Contains("Aufnahme läuft"));
            Check(clicks == 1 && reads == 2 && result.Text == first, "Start preserves snapshot without another measurement");
            config = Config.Replace("T31v2", "T32");
            manual.PerformClick();
            await Until(() => manual.Enabled);
            Check(clicks == 2 && reads == 3 && saved.Count == 2 && saved[1].Container!.Settings["graphicsDriverConfig.version"].Contains("T32"),
                "Second click reads actual config, not run cache");
            Check(result.Text.Contains("56 FPS (−4)") && result.Text.Contains("CPU 45 % (+5 Pp.)")
                && result.Text.Contains("GPU 88 % (−2 Pp.)"), "Compared to previous snapshot: " + result.Text);
            Check(changes.Text.StartsWith("Treiber: Turnip T31v2 → Turnip T32") && changes.Text.Contains("+1")
                && changes.AccessibleDescription?.Contains("Wrapper: DXVK → VKD3D") == true, "Driver first, all changes available");
            Check(toggle.Text == "Stopp" && Named("Status").Text.Contains("Aufnahme läuft") && recordings == 1
                && Named("Snapshot").Text.Contains("T31v2"), "Recording stays independent");
            foreach (var size in new[] { new Size(1880, 965), new Size(1920, 1000) })
            {
                form.ClientSize = size;
                Check(!form.HorizontalScroll.Visible && !form.VerticalScroll.Visible, "No scroll at " + size);
                foreach (Control c in form.Controls)
                    Check(c.Visible && form.ClientRectangle.Contains(c.Bounds) && form.Controls.Cast<Control>()
                        .All(other => c == other || !c.Bounds.IntersectsWith(other.Bounds)), "Layout: " + c.Name);
                foreach (Control c in new Control[] { manual, result, changes, Named("Status") })
                {
                    var text = TextRenderer.MeasureText(c.Text, c.Font);
                    Check(text.Width <= c.Width && text.Height <= c.Height, "Clipped: " + c.Text);
                }
            }
            var second = result.Text;
            toggle.PerformClick();
            await Until(() => toggle.Text == "Start");
            Check(clicks == 2 && reads == 3 && result.Text == second && recordings == 1, "Stop preserves snapshot");

            config = "";
            manual.PerformClick();
            await Until(() => manual.Enabled);
            Check(clicks == 3 && reads == 4 && saved.Count == 3 && saved.Last().Container == null
                && result.Text.Contains("57 FPS") && result.Text.Contains("CPU —") && result.Text.Contains("GPU —")
                && changes.Text.Contains("Container unbekannt") && !changes.AccessibleDescription!.Contains("Treiber"),
                "Missing values: " + result.Text + " / " + changes.Text);

            var status = Named("Status").Text;
            foreach (var expected in new[] { "Messung fehlgeschlagen", "Speichern fehlgeschlagen" })
            {
                manual.PerformClick();
                await Until(() => manual.Enabled);
                Check(result.Text.Contains(expected) && !result.Text.Contains("private") && changes.AccessibleDescription == null
                    && Named("Status").Text == status && saved.Count == 3, "Isolated failure: " + result.Text);
            }
            Check(clicks == 5 && reads == 5, "No container read on capture failure, no auto retry");
            manual.PerformClick();
            await Until(() => clicks == 6); // Close the window while the transport is waiting.
        }
    }

    private static void PacingReadout()
    {
        using var form = new MainForm(Path.Combine(Root, "Pacing"), (_, _, _) => throw new Exception("Unexpected capture"));
        Control Named(string key) => form.Controls.Find(key, true).Single();
        Check(form.Controls["PacingRhythm"] is Label { Text: "—" }, "Separate rhythm assessment starts empty");
        var rhythm = Named("PacingRhythm");
        var delta = Named("PacingDelta");
        var slow = Named("PacingOver50");
        var calm = Named("PresentedFps").ForeColor;
        var warning = Color.FromArgb(255, 142, 128);
        double[] Alternate(double a, double b) => Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? a : b).ToArray();
        form.ShowPacing(new(30, 30, 0, 100d / 3, Alternate(100d / 3, 100d / 3)));
        Check(rhythm.Text == "Gleichmäßig" && rhythm.ForeColor == calm && slow.Text == "0,0 %", "Even 30 FPS");
        form.ShowPacing(new(30, 30, 50, 55, Alternate(35d / 3, 55)));
        Check(rhythm.Text == "Ungleichmäßig" && rhythm.ForeColor == warning && slow.Text == "50,0 %",
            "Same 30 FPS but alternating short and long intervals");
        form.ShowPacing(new(49, 48, 0, 25, Alternate(1000d / 60, 25)));
        Check(rhythm.Text == "Gleichmäßig" && delta.ForeColor != warning, "Normal 120 Hz cadence");
        form.ShowPacing(new(47.6, 26.33, 39.3, 58, Alternate(25, 58)));
        Check(Named("ReportedFps").Text == "47,6" && Named("PresentedFps").Text == "26,3" && delta.Text == "−21,3"
            && delta.ForeColor == warning && slow.Text == "39,3 %" && rhythm.Text == "Ungleichmäßig", "Vivid mismatch");
        foreach (var size in new[] { new Size(1880, 965), new Size(1920, 1000) })
        {
            form.ClientSize = size;
            foreach (Control c in form.Controls.Cast<Control>().Where(c => c.Top >= Named("PacingState").Top
                && c.Bottom <= Named("PacingWindow").Bottom && c is Label))
            {
                var text = TextRenderer.MeasureText(c.Text, c.Font);
                Check(text.Width + c.Padding.Horizontal <= c.Width && text.Height + c.Padding.Vertical <= c.Height,
                    $"Clipped pacing label: {c.Text} {text} in {c.Size}");
            }
        }
        Check(form.Controls["PacingTrace"] is { AccessibleRole: AccessibleRole.Chart }, "Visible interval trace");
        var trace = Named("PacingTrace");
        Check(trace.AccessibilityObject.Name?.Contains("Bildabstände") == true && trace.AccessibleDescription?.Contains("58,0 ms") == true,
            "Accessible trace and P95");
        using var bitmap = new Bitmap(trace.Width, trace.Height);
        trace.DrawToBitmap(bitmap, trace.ClientRectangle);
        // Scan the chart body left to right, counting alternating short and long caps, not just a mean line.
        var caps = new List<int>();
        for (int x = 0; x < bitmap.Width; x++)
        {
            for (int y = bitmap.Height / 4; y < bitmap.Height; y++)
            {
                int pixel = bitmap.GetPixel(x, y).ToArgb();
                if (pixel != calm.ToArgb() && pixel != warning.ToArgb()) continue;
                if (caps.LastOrDefault() != pixel) caps.Add(pixel);
                break;
            }
        }
        Check(caps.Count == 60 && caps[0] == calm.ToArgb(), "All 60 intervals in order with slow peaks highlighted");
        form.ShowPacing(new(0, null, null, null, []));
        Check(Named("ReportedFps").Text == "0,0" && Named("PresentedFps").Text == "—" && delta.Text == "—"
            && slow.Text == "—" && rhythm.Text == "—", "Reported zero does not create presentation data");
        Check(trace.AccessibleDescription?.Contains("Keine Bildabstände") == true, "No stale trace");
        Console.WriteLine("PASS pacing strip / 30 FPS cadence / Vivid / missing / layout");
    }

    private static void WindowLifecycle()
    {
        Application.SetHighDpiMode(HighDpiMode.DpiUnaware);
        Application.EnableVisualStyles();
        int calls = 0, reads = 0, deepCalls = 0;
        var deepStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deepFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<Sample>? nextSample = null;
        async Task FakeCapture(Action<Sample> send, CancellationToken token, Action<string, string> identified)
        {
            int number = Interlocked.Increment(ref calls);
            identified("TEST-DEVICE-01", "Test.exe");
            identified("TEST-DEVICE-01", "Test.exe"); // guard even against a duplicate notification
            var report = send;
            send = s => report(s with { DeviceUnixMs = number == 3 && s.PresentNs.Length == 1 ? Now - 500 : Now,
                DisplayResolution = "1920x1080" });
            nextSample = send;
            send(Ring(10) with { Layer = "gndrm-scanout#2835" });
            send(Ring(10, 20, 40) with { CpuMHz = 3200, CpuCoreMHz = [1804.8, null, 1804.8, 1804.8, 1804.8, 1804.8, 3200, 3200],
                Layer = "gndrm-scanout#2835", CpuUsagePercent = 0, GpuUsagePercent = 100,
                GpuMHz = 1250, CpuTempC = 63.8, GpuTempC = 61,
                SkinTempC = 42.3, ThermalStatus = 4, ContainerInfo = "FEX" });
            if (number == 2) throw new IOException("Kabel getrennt");
            if (number == 4)
            {
                send(Ring() with { GameNative = new(101, 28, 54, 30, 50) });
                await deepFailed.Task.WaitAsync(TimeSpan.FromSeconds(2));
                throw new InvalidOperationException("Spiel beendet");
            }
            await Task.Delay(Timeout.Infinite, token);
        }

        string output = Path.Combine(Root, "Window");
        bool cancelled = false;
        var reader = new ContainerReader(async (_, token) =>
        {
            int call = Interlocked.Increment(ref reads);
            if (call == 1) return Config.Replace("bg3_dx11.exe", "test.exe").Replace("Auto", "sgsr2_gpu")
                .Replace("123456789", "123456789\n@mesa 186030")
                .Replace("\"envVars\":\"secret\"", "\"envVars\":\"MESA_SHADER_CACHE_MAX_SIZE=2048M TOKEN=secret\"");
            if (call == 4)
            {
                using var observe = token.Register(() => cancelled = true);
                await Task.Delay(1500, token);
                return Config.Replace("bg3_dx11.exe", "test.exe");
            }
            throw new FileNotFoundException("secret");
        });
        int scalingReads = 0;
        Task<string> Scaling(CancellationToken token)
        {
            Interlocked.Increment(ref scalingReads);
            return Task.FromResult(ActiveGpu);
        }
        using var form = new MainForm(output, FakeCapture, reader, Scaling) { Opacity = 0, ShowInTaskbar = false };
        Check(form.RecordDeep == null, "Fake capture has no device recorder");
        Check(form.Controls["ManualSnapshot"] is Button { Text: "Snapshot · 1 s", Enabled: false },
            "Snapshot is visible but cannot access a device in offline tests");
        string? recordedFolder = null;
        bool cleaned = false;
        form.RecordDeep = async (target, serial, exe, token) =>
        {
            Interlocked.Increment(ref deepCalls);
            if (calls == 4)
            {
                deepFailed.TrySetResult();
                throw new IOException("optional recorder unavailable");
            }
            recordedFolder = serial == "TEST-DEVICE-01" && exe == "Test.exe" ? target : null;
            var point = new DeepPoint(Now, 42, 500, 8192, [new ThreadPoint(44, "DXVK compiler", 88, 30, 55, "S")], "OK");
            File.WriteAllText(Path.Combine(target, "deep.jsonl"), JsonSerializer.Serialize(point,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }) + Environment.NewLine);
            deepStarted.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { await Task.Delay(30); cleaned = true; }
        };
        Exception? failure = null;
        form.Shown += async (_, _) =>
        {
            try { await Exercise(); }
            catch (Exception ex) { failure = ex; }
            finally { form.Close(); }
        };
        Application.Run(form);
        if (failure != null) throw new Exception("WinForms lifecycle", failure);
        Console.WriteLine("PASS WinForms idle / start / live / stop / failure");

        async Task Exercise()
        {
            Control Named(string key) => form.Controls.Find(key, true).Single();
            Check(calls == 0 && reads == 0 && !Directory.Exists(output), "No startup scan or files");
            Check(form.ShowIcon && form.Icon != null, "Custom window icon visible");
            using var artwork = typeof(MainForm).Assembly.GetManifestResourceStream("OdinBench.OdinBench.ico");
            Check(artwork != null, "Single-file app must embed the icon");
            using var ico = new BinaryReader(artwork!);
            int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
            Check(ico.ReadUInt32() == 65536 && ico.ReadUInt16() == sizes.Length, "Multi-resolution ICO");
            foreach (int size in sizes)
            {
                var entry = ico.ReadBytes(16);
                Check(entry[0] == size % 256 && entry[1] == size % 256 && entry[6] == 32, $"RGBA icon {size}");
            }
            var toggle = (Button)Named("Toggle");
            Check(toggle.Text == "Start", "Idle state");
            var banner = Named("Brand");
            var brandColor = banner.ForeColor;
            var deep = (CheckBox)Named("DeepAnalysis");
            Check(deep.Visible && deep.Enabled && !deep.Checked && deep.Text == "Tiefenanalyse", "Deep opt-in only");
            Check(form.StartPosition == FormStartPosition.Manual, "Explicit monitor placement before native handle creation");
            Check(form.MaximizeBox && form.FormBorderStyle == FormBorderStyle.Sizable, "Movable and resizable dashboard");
            form.ClientSize = new Size(1200, 660);
            Check(form.AutoScroll && form.DisplayRectangle.Width > form.ClientSize.Width, "Small display scroll fallback");
            form.ClientSize = new Size(1880, 965);
            Check(!form.HorizontalScroll.Visible && !form.VerticalScroll.Visible, "No dashboard scroll at 1080p");
            foreach (Control c in form.Controls)
            {
                Check(c.Visible && form.ClientRectangle.Contains(c.Bounds), "Visible within dashboard: " + c.Name);
                Check(c is not TabControl && !new[] { "ExportSource", "PickExport", "RemoveExport", "ExportSettings", "Location", "Folder", "Open", "StutterAnalysis" }.Contains(c.Name), "No old navigation: " + c.Name);
                Check(form.Controls.Cast<Control>().All(other => c == other || !c.Bounds.IntersectsWith(other.Bounds)), "Overlap: " + c.Name);
            }
            foreach (string key in new[] { "Performance", "Longest", "Snapshot", "Upscaling" })
                Check(Named(key) is TextBox { ReadOnly: true, Visible: true, ScrollBars: ScrollBars.None }, "Always visible: " + key);
            foreach (Control header in new Control[] { banner, toggle, deep })
            {
                Check(form.Controls.Cast<Control>().All(c => c == header || !c.Bounds.IntersectsWith(header.Bounds)), "Header overlap: " + header.Text);
                foreach (int dpi in new[] { 96, 144 })
                {
                    using var font = new Font(header.Font.FontFamily, header.Font.SizeInPoints * dpi / 72, header.Font.Style, GraphicsUnit.Pixel);
                    var size = TextRenderer.MeasureText(header.Text, font);
                    Check(size.Width + (header == deep ? 24 : 4) * dpi / 96 <= header.Width * dpi / form.DeviceDpi
                        && size.Height <= header.Height * dpi / form.DeviceDpi, "Clipped header at " + dpi + ": " + header.Text);
                }
            }
            Check(banner.Text == "ODINBENCH    /    GAMENATIVE", "Normal header");
            Check(Named("Snapshot").Text.Contains("unbekannt") && Named("SkinTempC").Text == "—", "Unknown until supplied");
            toggle.PerformClick();
            Check(toggle.Text == "Stopp" && !deep.Enabled, "Analysis available, capture option locked");
            await Until(() => Named("Frames").Text == "2");
            Check(form.Controls["PresentedFps"] is Label { Text: "50,0" } presented
                && presented.Top > Named("ManualSnapshot").Bottom && presented.Bottom < Named("ElapsedTitle").Top
                && presented.Font.Size > Named("ReportedFps").Font.Size && Named("ReportedFps").Text == "—"
                && Named("PacingWindow").Text.Contains("2 s") && Named("FpsTitle").Text.Contains("Lauf"),
                "Prominent current presentation above run stats; no invented GameNative reading");
            Check(Named("ContainerInfo").Text.Contains("FEX"), "Separate live info");
            Check(Named("CpuMHzTitle").Text == "CPU · MHz (Gruppentakt)", "CPU unit and shared policy title");
            var cores = Enumerable.Range(0, 8).Select(i => Named($"CpuCore{i}")).ToArray();
            Check(cores.Select(c => c.Text).SequenceEqual(["0: 1805", "1: —", "2: 1805", "3: 1805", "4: 1805", "5: 1805", "6: 3200", "7: 3200"]),
                "Two clusters, missing CPU does not shift later IDs");
            Check(Named("GpuMHz").Text.Contains("1250")
                && Named("CpuTempC").Text.Contains("63,8") && Named("GpuTempC").Text.Contains("61,0")
                && Named("SkinTempC").Text.Contains("42,3") && Named("ThermalStatus").Text.Contains("4")
                && Named("ThermalStatus").ForeColor != Named("GpuTempC").ForeColor, "Clocks, temperatures and thermal warning");
            Check(Named("Status").Text.Contains("gndrm-scanout#2835"), "Exact scanout source visible");
            Check(Named("CpuUsagePercent").Text == "0 %" && Named("GpuUsagePercent").Text == "100 %", "Live system load");
            Check(Named("CpuUsageStats").Text.Contains("Ø 0 %") && Named("GpuUsageStats").Text.Contains("Max. 100 %"), "System usage mean and peak");
            var sensors = new[] { "CpuUsagePercent", "GpuUsagePercent", "GpuMHz", "CpuTempC", "GpuTempC", "SkinTempC", "ThermalStatus" }
                .SelectMany(name => new[] { Named(name), Named(name + "Title") }).Concat(cores).Append(Named("CpuMHzTitle")).ToArray();
            foreach (var label in sensors)
            {
                Check(sensors.All(other => other == label || !label.Bounds.IntersectsWith(other.Bounds)), "Overlapping: " + label.Name);
                foreach (var dpi in new[] { 96, 144 })
                {
                    using var font = new Font(label.Font.FontFamily, label.Font.SizeInPoints * dpi / 72, label.Font.Style, GraphicsUnit.Pixel);
                    var size = TextRenderer.MeasureText(label.Text, font);
                    Check(size.Width <= label.Width * dpi / form.DeviceDpi && size.Height <= (label.Height - label.Padding.Vertical) * dpi / form.DeviceDpi,
                        $"Clipped at {dpi} dpi: {label.Text} ({size}, {label.Size}, {form.DeviceDpi})");
                }
            }
            Check(Named("Game").Text.Contains("Test.exe") && Named("Fps").Text.StartsWith("50"), "Live sample");
            Check(Named("Status").Text.Contains("SurfaceFlinger"), "SurfaceFlinger identified");
            Check(Named("Performance").Visible && Named("Performance").Text.Contains("1 % Low") && Named("Performance").Text.Contains("0,1 % Low")
                && Named("Performance").Text.Contains("50,00") && Named("Performance").Text.Contains("P99,9") && Named("Performance").Text.Contains("200 ms"), "Exact live dashboard");
            Check(Named("Longest").Visible && Named("Longest").Text.Contains("+0,020") && Named("Longest").Text.Contains("20,00"), "Relative timestamps");
            await Until(() => Named("Snapshot").Text.Contains("123456789"));
            foreach (string value in new[] { "1920x1080", "proton-11.0-3-arm64ec-2", "FEXCore", "2611-gn-13", "EXTREME", "dxvk", "2.6.2-1-gplasync-0", "maxDeviceMemory", "T31v2 (@Mr_Purple_666)", "gamescope" })
                Check(Named("Snapshot").Visible && Named("Snapshot").Text.Contains(value), "Readable detail: " + value);
            foreach (var value in new[] { "bei Start", "Upscaler: Snapdragon SGSR 2 · GPU", "Schärfe: 85 %", "NPU-Sync: Asynchron",
                "Spoof: Aus", "NPU-Profil: Turbo", "Ultra Performance: Aus" })
                Check(Named("Snapshot").Text.Contains(value), "Container setting: " + value);
            Check(reads == 1 && !Named("Snapshot").Text.Contains("secret"), "One sanitized read");
            var panel = (TextBox)Named("Snapshot");
            const string line = "Mesa-Cache: 2048M · Belegt: 181,67 MiB";
            int startMesa = panel.Text.IndexOf(line, StringComparison.Ordinal);
            Check(startMesa >= 0, "Mesa dashboard line");
            foreach (var size in new[] { new Size(1920, 1000), new Size(1880, 965) })
            {
                form.ClientSize = size;
                var firstChar = panel.GetPositionFromCharIndex(startMesa);
                var lastChar = panel.GetPositionFromCharIndex(startMesa + line.Length - 1);
                Check(firstChar.Y == lastChar.Y && lastChar.Y + panel.Font.Height <= panel.ClientSize.Height
                    && lastChar.Y > 0 && lastChar.X > firstChar.X && panel.GetPositionFromCharIndex(0).Y >= 0,
                    $"Mesa clipped or wrapped: {size}, {firstChar}, {lastChar}, {panel.Font.Height}, {panel.ClientSize}");
            }
            Check(banner.Text == "ODINBENCH    /    GAMENATIVE" && banner.ForeColor == brandColor, "Critical level keeps normal header");
            await Until(() => scalingReads > 0);
            long last = 40;
            foreach (int level in new[] { 4, 5, 6, 3, 3, 2, 1, 0 })
            {
                var before = Named("Frames").Text;
                nextSample!(Ring(last, last + 1) with { Layer = "gndrm-scanout#2835", ThermalStatus = level });
                last++;
                await Until(() => Named("Frames").Text != before);
                Check(cores.Select(c => c.Text).SequenceEqual(Enumerable.Range(0, 8).Select(i => $"{i}: —")), "Missing sample clears every core");
                Check(Named("CpuUsagePercent").Text == "—" && Named("GpuUsagePercent").Text == "—", "Missing load clears both values");
                Check(Named("ThermalStatus").Text.Contains(level.ToString()), "Current thermal level");
                Check(toggle.Enabled && toggle.Text == "Stopp" && Named("Status").Text.Contains("läuft"), "Nonblocking capture");
                Check(banner.Visible && banner.Text == "ODINBENCH    /    GAMENATIVE" && banner.ForeColor == brandColor,
                    "Header independent of thermal level: " + level);
                var tile = Named("ThermalStatus");
                Check(tile.Text == (level >= 4 ? $"{level} · kritisch" : level == 3 ? "3 · hoch" : $"Stufe {level}")
                    && tile.ForeColor == (level >= 3 ? Color.FromArgb(255, 142, 128) : level == 2 ? Color.Gold : Named("GpuTempC").ForeColor),
                    "Thermal tile severity: " + level);
            }
            Check(Named("ScalingStatus").Text.Contains("Aktiv") && Named("Upscaling").Text.Contains("FSR3.1-GPU"), "Live scaling status");
            var runs = (ComboBox)Named("Runs");
            var events = (ComboBox)Named("Events");
            Check(!form.Controls.ContainsKey("Details") && new[] { "Summary", "Hint", "Explanation", "Chart", "Threads", "Caveat" }
                .All(k => Named(k).Visible), "Visual analysis replaces text details");
            var chart = Named("Chart");
            var stream = Enumerable.Range(0, 23).Select(i => last + i * 17).ToArray();
            nextSample!(Ring(stream));
            last = stream[^1];
            nextSample!(Ring(last, last + 607) with { CpuMHz = 3200, GpuMHz = 1200, CpuUsagePercent = 62.5,
                GpuUsagePercent = 99, ReadSectors = 67283, MajorFaults = 12, MemoryStallUs = 13000, IoStallUs = 43000 });
            nextSample!(Ring(last + 607, last + 623));
            await Until(() => events.Items.Count == 20 && events.Text.Contains("607,00"));
            Check(events.SelectedIndex == 0 && events.Text.Contains("0:01.009") && Named("Worst").Text.Contains("607,00 ms")
                && Named("WorstTime").Text.Contains("0:01.009") && new[] { "Over50", "Over100", "Over200" }.All(k => Named(k).Text == "1"),
                "Follow longest frame live with its end time and cumulative counts");
            Check(runs.Text.Contains("UTC") && !runs.Text.Contains('-') && Named("Hint").Text.Length is > 0 and <= 48
                && Named("Explanation").Text.Length is > 0 and <= 150, "Readable run and concise assessment");
            Check(new[] { "Davor", "Im Messfenster", "Danach", "System", "13 ms", "43 ms", "62,5 %", "99 %", "—" }
                .All(part => chart.Text.Contains(part)), "Live sensor evidence for the 607 ms frame: " + chart.Text);
            string peakChart = chart.Text;
            Check(Named("Longest").Text.Contains("20.  +") && Named("Longest").Text.Contains("607,00"), "Full top 20");
            foreach (Size target in new[] { new Size(1920, 1000), new Size(1880, 965) })
            {
                form.ClientSize = target;
                Check(!form.HorizontalScroll.Visible && !form.VerticalScroll.Visible, "No scroll after resizing to " + target);
                foreach (var key in new[] { "Hint", "Explanation", "Worst", "WorstTime", "Caveat", "Summary" })
                {
                    var label = Named(key);
                    var size = TextRenderer.MeasureText(label.Text, label.Font, new Size(label.Width - label.Padding.Horizontal, 0), TextFormatFlags.WordBreak);
                    Check(size.Height <= label.Height && form.ClientRectangle.Contains(label.Bounds), "Clipped analysis: " + key);
                }
                using var picture = new Bitmap(chart.Width, chart.Height);
                chart.DrawToBitmap(picture, chart.ClientRectangle);
                // The selected window must contain a real load bar, not just text or the background tint.
                int mint = Named("Hint").ForeColor.ToArgb();
                Check(form.ClientRectangle.Contains(chart.Bounds) && Enumerable.Range(picture.Height / 2, picture.Height / 2)
                    .Any(y => Enumerable.Range(0, picture.Width).Count(x => picture.GetPixel(x, y).ToArgb() == mint) > picture.Width / 7),
                    "Rendered high GPU load in the comparison at " + target);
                foreach (string key in new[] { "Performance", "Longest", "Snapshot", "Upscaling" })
                {
                    var box = (TextBox)Named(key);
                    if (key is "Snapshot" or "Upscaling")
                        Check(box.ScrollBars == ScrollBars.None && box.GetPositionFromCharIndex(0).Y >= 0
                            && box.GetLineFromCharIndex(box.Text.TrimEnd().Length - 1) == box.Text.TrimEnd().Count(c => c == '\n'),
                            $"No scroll or wrapping in {key} at {target}: {box.Text}");
                    int end = box.Text.TrimEnd().Length - 1;
                    var pos = box.GetPositionFromCharIndex(end);
                    Check(end > 0 && pos.Y + box.Font.Height <= box.ClientSize.Height && pos.X < box.ClientSize.Width,
                        $"Visible last character in {key}: {pos} / {box.ClientSize}, {box.Font.Height}");
                    Check(box.GetPositionFromCharIndex(0).X >= 6, "Readable text inset: " + key);
                }
            }
            events.SelectedIndex = 1;
            Check(chart.Text != peakChart && Named("Worst").Text.Contains("607,00 ms") && events.Text.Contains("Rang 2") && !events.Text.Contains("607,00"),
                "Inspect another event without losing the worst frame");
            toggle.PerformClick();
            await Until(() => toggle.Text == "Start");
            Check(Named("PresentedFps").Text != "—" && Named("PacingState").Text == "Zuletzt",
                "Last presentation stays visible after stop");
            Check(deep.Enabled && !deep.Checked && deepCalls == 0, "Deep remains off after stop");
            var first = Directory.GetDirectories(output).Single();
            var detail = Named("Upscaling");
            foreach (var part in new[] { "Ergebnis", "Gewählt: Snapdragon SGSR 2 · GPU", "Steuerung: FSR 3 · GPU", "85 %", "FSR3.1-GPU", "1280x720 → 1920x1080",
                "Display bei Start: 1920x1080", "1,15 ms", "0 ms", "Upscaling-Aufrufe: 42", "SurfaceFlinger" })
                Check(detail.Visible && detail.Text.Contains(part), "Upscaling detail: " + part + " / " + detail.Text);
            Check(Named("ScalingStatus").Visible && Named("ScalingStatus").Text.Contains("FSR3.1-GPU"), "Compact result");
            var tail = JsonSerializer.Deserialize<JsonElement>(File.ReadLines(Path.Combine(first, "samples.jsonl")).Last());
            foreach (var data in new[] { tail, ReadSummary(first) })
            {
                var scaling = data.GetProperty("upscaling");
                Check(data.GetProperty("displayResolution").GetString() == "1920x1080" && scaling.GetProperty("active").GetBoolean()
                    && scaling.GetProperty("dispatches").GetInt64() == 42 && scaling.GetProperty("selectedBackend").GetString() == "sgsr2_gpu"
                    && scaling.GetProperty("selectedSharpnessPercent").GetInt32() == 85 && scaling.GetProperty("gpuMs").GetDouble() == 1.15
                    && !data.GetRawText().Contains("secret"), "Same safe upscaling for sample and summary, separate display");
            }
            var row = JsonSerializer.Deserialize<JsonElement>(File.ReadLines(Path.Combine(first, "samples.jsonl")).Skip(1).First());
            Check(row.GetProperty("cpuMHz").GetDouble() == 3200 && row.GetProperty("cpuCoreMHz").GetRawText() == "[1804.8,null,1804.8,1804.8,1804.8,1804.8,3200,3200]",
                "JSONL includes aggregate and nullable clocks by ID");
            var levels = File.ReadLines(Path.Combine(first, "samples.jsonl"))
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line).GetProperty("thermalStatus").GetInt32());
            Check(levels.SequenceEqual(new[] { 2, 4, 4, 5, 6, 3, 3, 2, 1, 0, 2, 2, 2 }), "Record every thermal level in order");
            Check(ReadSummary(first).GetProperty("containerExport").ValueKind == JsonValueKind.Null, "Legacy field retained without import");
            var active = ReadSummary(first).GetProperty("activeContainer");
            var settings = active.GetProperty("settings");
            foreach (var (key, value) in new[] { ("Backend", "sgsr2_gpu"), ("Sync", "async"), ("Sharpness", "85"),
                ("Spoof", "off"), ("Power", "turbo"), ("UltraPerf", "0") })
                Check(settings.GetProperty("extraData.neuralscale" + key).GetString() == value, "Raw summary: " + key);
            Check(active.GetProperty("id").GetString() == "CUSTOM_GAME_123456789" && active.GetProperty("source").GetString()!.Contains("OdinRoot")
                && !active.GetRawText().Contains("Wine10") && !active.GetRawText().Contains("secret") && !File.ReadAllText(Path.Combine(first, "samples.jsonl")).Contains("123456789"), "Snapshot separate from manual import and samples");
            Check(Named("Performance").Text.Contains("Ergebnis") && Named("Performance").Text.Contains("1 % Low"), "Final stats after stop");
            Check(!ReadSummary(first).GetProperty("incomplete").GetBoolean(), "Normal cancellation");
            toggle.PerformClick();
            Check(Named("PresentedFps").Text == "—" && Named("PacingState").Text == "Aktuell", "Restart clears pacing");
            await Until(() => toggle.Text == "Start");
            var second = Directory.GetDirectories(output).Single(x => x != first);
            Check(ReadSummary(second).GetProperty("containerExport").ValueKind == JsonValueKind.Null, "No stale selection");
            Check(reads == 2 && ReadSummary(second).GetProperty("activeContainer").ValueKind == JsonValueKind.Null && !Named("Snapshot").Text.Contains("123456789")
                && Named("Snapshot").Text.Contains("unbekannt") && Named("Performance").Text.Contains("50,00"), "Missing helper does not lose capture or reuse stale config");
            Check(!detail.Text.Contains("FSR3") && ReadSummary(second).GetProperty("upscaling").GetProperty("active").ValueKind == JsonValueKind.Null,
                "New game clears all scaling activity");
            Check(Named("Status").Text.Contains("Kabel getrennt"), "Actionable error: " + Named("Status").Text);
            Check(ReadSummary(second).GetProperty("incomplete").GetBoolean() && !File.ReadAllText(Path.Combine(second, "summary.json")).Contains("Kabel getrennt"), "Partial export without raw exception text");
            await Until(() => runs.Items.Count == 2 && events.Items.Count == 1);
            runs.SelectedIndex = runs.SelectedIndex == 0 ? 1 : 0;
            await Until(() => events.Items.Count == 20 && events.Text.Contains("607,00"));
            Check(chart.Text == peakChart && Named("Summary").Text.Contains("Test.exe") && !Named("Snapshot").Text.Contains("123456789"), "History changes analysis only");
            deep.Checked = true;
            toggle.PerformClick();
            await Until(() => Named("Frames").Text == "2");
            await deepStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Check(recordedFolder != null && File.Exists(Path.Combine(recordedFolder, "samples.jsonl")) && deepCalls == 1,
                "Deep once with trusted identity");
            nextSample!(MemorySample() with { GameNative = new(1234, 31.05, 49.6, 33.27, 33.57), ThermalStatus = 5 });
            await Until(() => Named("ThermalStatus").Text.Contains("5"));
            Check(Named("Status").Text.Contains("GameNative") && Named("Fps").Text.StartsWith("31,") && Named("Maximum").Text == "49,6"
                && Named("MaximumTitle").Text.Contains("Fenster") && Named("Frames").Text == "—", "Window metrics distinct from SF");
            Check(Named("Performance").Text.Contains("Median") && Named("Performance").Text.Contains("33,27") && Named("Performance").Text.Contains("33,57"), "Window details live");
            foreach (var (name, value) in new Dictionary<string, string> {
                ["SystemRam"] = "14,00 / 16,00", ["HudRam"] = "10,00", ["Available"] = "5,00", ["GameRss"] = "6,00",
                ["VmSwap"] = "0,50", ["Kgsl"] = "3,00", ["Zram"] = "2,00 / 8,00", ["ZramPhysical"] = "1,00" })
            {
                Check(form.Controls.ContainsKey(name) && Named(name).Text == value + " GiB", "Live memory: " + name);
                foreach (var suffix in new[] { "", "Title", "Peak" })
                {
                    var label = Named(name + suffix);
                    Check(TextRenderer.MeasureText(label.Text, label.Font).Width <= label.Width, "Clipped memory: " + label.Text);
                }
            }
            nextSample!(Ring() with { SwapTotalKiB = 0, RssKiB = null, AvailableKiB = null });
            await Until(() => Named("ThermalStatus").Text.Contains("2"));
            Check(Named("Zram").Text == "Aus" && Named("ZramPhysical").Text == "Aus" && Named("GameRss").Text == "—"
                && Named("GameRssPeak").Text.Contains("6,00") && Named("SystemRam").Text == "—", "Off vs unknown, retain peaks");
            nextSample!(Ring() with { SwapTotalKiB = null, ThermalStatus = 1 });
            await Until(() => Named("ThermalStatus").Text.Contains("1"));
            Check(Named("Zram").Text == "—" && Named("ZramPhysical").Text == "—", "ZRAM missing, not off");
            Check(Named("Status").Text.Contains("nur Sensoren") && Named("Fps").Text == "—" && Named("Maximum").Text == "—", "Sensors only clear FPS");
            toggle.PerformClick();
            await Until(() => toggle.Text == "Start");
            await Until(() => Named("Threads").Text.Contains("DXVK compiler"));
            Check(chart.Text.Contains("30 ms") && chart.Text.Contains("Spiel"), "Recorded threads in final analysis");
            Check(cleaned && deep.Enabled, "Await deep cleanup before allowing restart");
            Check(Named("Performance").Text.Contains("33,57"), "Window stats survive sensors-only tail");
            toggle.PerformClick();
            await Until(() => toggle.Text == "Start");
            await Until(() => runs.Items.Count == 4 && Named("Summary").Text.Contains("GameNative"));
            Check(deepCalls == 2 && deep.Enabled, "Deep errors isolated from game exit");
            Check(cancelled && Named("Snapshot").Text.Contains("unbekannt"), "Stop pending read on process exit; no stale match");
            Check(Named("Status").Text.Contains("Spiel beendet") && Named("Performance").Text.Contains("Ergebnis")
                && Named("Performance").Text.Contains("28,00") && Named("Performance").Text.Contains("54,00"), "Final window stats on process exit");
        }
    }

    private static void RollingRing()
    {
        using var run = new RunLog(Root);
        run.Append(Ring(10, 20));
        run.Append(Ring(900, 20, 880, 900));
        run.Append(Ring(20, 880, 900));
        var live = run.Append(Ring(880, 900, 930));
        Check(live.FrameCount == 3, "Count new presents once, excluding baseline");
        Check(live.Fps == 40 && live.MaxFrameMs == 30, "Exclude the interval across start");
        using var reader = new StreamReader(new FileStream(Path.Combine(run.Folder, "samples.jsonl"),
            FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var lines = reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Check(lines.Length == 4, "Each snapshot is flushed immediately");
        var rows = lines.Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Check(rows[0].GetProperty("baseline").GetBoolean() && rows[0].GetProperty("presentNs").GetArrayLength() == 0, "Empty baseline");
        Check(rows[1].GetProperty("presentNs").EnumerateArray().Select(v => v.GetInt64()).SequenceEqual(new long[] {880000000, 900000000}), "Sorted, distinct nanoseconds");
        Check(rows[2].GetProperty("presentNs").GetArrayLength() == 0 && !rows[2].GetProperty("gap").GetBoolean(), "Stationary ring");
        Check(rows[3].GetProperty("hostElapsedMs").GetDouble() >= 0, "Host clock");
        var original = JsonSerializer.SerializeToElement(Ring(930), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach (var field in original.EnumerateObject())
            Check(rows[3].GetProperty(field.Name).GetRawText() == field.Value.GetRawText(), field.Name);
        Console.WriteLine("PASS rolling ring / live metrics / incremental JSONL");
    }
}