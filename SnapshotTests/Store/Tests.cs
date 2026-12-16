using System.Text.Json;
using OdinBench;

var root = Directory.CreateTempSubdirectory("OdinStore-").FullName;
string runs = Path.Combine(root, "Runs");
string folder = Path.Combine(root, "Snapshots");
var first = new SnapshotReading("Device1", "bg3_dx11.exe (PID 6485)", "gndrm-scanout#555",
    DateTimeOffset.UnixEpoch.AddDays(1), 1000, 40, 40, 52.5, null);
try
{
    var sensors = SnapshotStore.Save(runs + Path.DirectorySeparatorChar, first, null);
    Check(sensors.Current == new SavedSnapshot(first, null) && sensors.Previous == null, "Sensor-only result");
    var file = Directory.GetFiles(folder).Single();
    using var data = JsonDocument.Parse(File.ReadAllBytes(file));
    var json = data.RootElement;
    Check(!Directory.Exists(runs) && Path.GetExtension(file) == ".json", "Only a sibling snapshot file");
    Check(json.GetProperty("reading").GetProperty("fps").GetDouble() == 40
        && json.GetProperty("reading").GetProperty("gpuPercent").ValueKind == JsonValueKind.Null
        && json.GetProperty("container").ValueKind == JsonValueKind.Null
        && json.GetProperty("previousFile").ValueKind == JsonValueKind.Null
        && json.GetProperty("changes").ValueKind == JsonValueKind.Null, "Sensor-only JSON; no claim of unchanged settings");

    const string driver = "graphicsDriverConfig.version";
    var old = new ContainerSnapshot("CUSTOM_GAME_123", new Dictionary<string, string>
    {
        [driver] = "Turnip T30 (@Tester)", ["fexcorePreset"] = "CUSTOM-1", ["screenSize"] = "1280x720",
        ["extraData.neuralscaleBackend"] = "fsr3_gpu", ["extraData.neuralscaleSharpness"] = "75",
        ["password"] = "secret", ["extraData.token"] = "secret", ["dxwrapper"] = "token=secret",
        ["dxwrapperConfig"] = "version=secret", ["wineVersion"] = "secret@example.org"
    });
    var baseline = SnapshotStore.Save(runs, first, old);
    var baselineFile = Directory.GetFiles(folder).Single(f => f != file);
    string text = File.ReadAllText(baselineFile);
    Check(baseline.Previous == null && baseline.Current.Container?.Settings.Count == 5
        && !text.Contains("secret") && !text.Contains("bei Start") && text.Contains("fsr3_gpu")
        && text.Contains("CUSTOM-1") && text.Contains("Turnip T30 (@Tester)"), "Reapply active container allowlist; keep raw IDs");
    var bad = SnapshotStore.Save(runs, first, old with { Id = "invalid-123" });
    Check(bad.Current.Container == null && bad.Previous == null, "Unvalidated ID cannot identify a container");

    SnapshotReading Next(int seconds) => first with { StartedUtc = first.StartedUtc.AddSeconds(seconds) };
    SnapshotStore.Save(runs, Next(1) with { Serial = "device1" }, old);
    SnapshotStore.Save(runs, Next(2) with { Game = "other.exe (PID 6485)" }, old);
    SnapshotStore.Save(runs, Next(3), old with { Id = "STEAM_123" });
    SnapshotStore.Save(runs, Next(4), null);
    var second = Next(5) with { Game = "BG3_DX11.EXE (PID 712)", Layer = "other", Frames = 46, Fps = 46,
        CpuPercent = 45, GpuPercent = 24 };
    var priorFiles = Directory.GetFiles(folder);
    var pair = SnapshotStore.Save(runs, second, old);
    Check(pair.Previous?.Reading == first && pair.Previous.Container?.Id == old.Id && pair.Changes.Length == 0,
        "Match only device + exe ignoring PID and case + container, ignoring intervening sensor-only data");
    var secondFile = Directory.GetFiles(folder).Except(priorFiles).Single();
    using var pairData = JsonDocument.Parse(File.ReadAllBytes(secondFile));
    var deltas = pairData.RootElement.GetProperty("deltas");
    Check(pairData.RootElement.GetProperty("previousFile").GetString() == Path.GetFileName(baselineFile)
        && deltas.GetProperty("fps").GetDouble() == 6 && deltas.GetProperty("cpuPercentagePoints").GetDouble() == -7.5
        && deltas.GetProperty("gpuPercentagePoints").ValueKind == JsonValueKind.Null,
        "Reference previous file with signed differences and null unknown GPU");

    const string ns = "extraData.neuralscale";
    var settings = new Dictionary<string, string>(old.Settings)
    {
        [driver] = "Turnip T31", ["screenSize"] = "unknown", ["fexcorePreset"] = "CUSTOM-2",
        [ns + "Backend"] = "fsr4_1_full_npu", ["wineVersion"] = "Wine-10", ["emulator"] = "FEX",
        ["displayServer"] = "X11", ["dxwrapper"] = "DXVK", ["dxwrapperConfig.version"] = "2.6",
        ["dxwrapperConfig.maxDeviceMemory"] = "4096", ["graphicsDriverConfig.maxDeviceMemory"] = "2048",
        ["fexcoreVersion"] = "2510", [ns + "Sync"] = "async", [ns + "Spoof"] = "off",
        [ns + "Power"] = "turbo", [ns + "UltraPerf"] = "1"
    };
    settings.Remove(ns + "Sharpness");
    priorFiles = Directory.GetFiles(folder);
    var diff = SnapshotStore.Save(runs, Next(6) with { GpuPercent = 30 }, new(old.Id, settings));
    Check(diff.Previous?.Reading == second && diff.Changes.SequenceEqual(new[]
    {
        "Treiber: Turnip T30 (@Tester) → Turnip T31", "FEX-Preset: CUSTOM-1 → CUSTOM-2",
        "Upscaler: FSR 3 GPU → FSR 4.1 Full NPU"
    }), "Newest previous; driver first, omit absent, newly visible and unknown values");
    string changedText = File.ReadAllText(Directory.GetFiles(folder).Except(priorFiles).Single());
    Check(changedText.Contains("Treiber: Turnip T30 (@Tester) → Turnip T31"), "Readable UTF-8 German diff without JSON Unicode escapes");
    using var changed = JsonDocument.Parse(changedText);
    Check(changed.RootElement.GetProperty("changes").EnumerateArray().Select(x => x.GetString()).SequenceEqual(diff.Changes)
        && changed.RootElement.GetProperty("deltas").GetProperty("gpuPercentagePoints").GetDouble() == 6
        && changed.RootElement.GetProperty("container").GetProperty("settings").GetProperty(ns + "Backend").GetString() == "fsr4_1_full_npu",
        "Persist the displayed diff, raw backend and signed GPU change");
    settings["screenSize"] = "1280x720";
    settings[ns + "Sharpness"] = "0";
    Check(SnapshotStore.Save(runs, Next(7), new(old.Id, settings)).Changes.Length == 0, "No change from a previously unknown value");
    var changedSettings = new Dictionary<string, string>
    {
        [driver] = "Turnip T32", ["screenSize"] = "1920x1080", ["fexcorePreset"] = "CUSTOM-3",
        [ns + "Backend"] = "off", ["wineVersion"] = "Wine-11", ["emulator"] = "BOX64",
        ["displayServer"] = "Wayland", ["dxwrapper"] = "WineD3D", ["dxwrapperConfig.version"] = "2.7",
        ["dxwrapperConfig.maxDeviceMemory"] = "0", ["graphicsDriverConfig.maxDeviceMemory"] = "4096",
        ["fexcoreVersion"] = "2611", [ns + "Sync"] = "sync", [ns + "Spoof"] = "on",
        [ns + "Power"] = "normal", [ns + "UltraPerf"] = "0", [ns + "Sharpness"] = "100"
    };
    var all = SnapshotStore.Save(runs, Next(8), new(old.Id, changedSettings));
    Check(all.Changes.Distinct().Count() == changedSettings.Count && all.Changes.Contains("Schärfe: 0 % → 100 %")
        && all.Changes.Contains("DX-Wrapper: DXVK → WineD3D") && all.Changes.Contains("Auflösung: 1280x720 → 1920x1080"),
        "Compare every captured setting including zero and off");

    // Damage real files with matching names to make sure history is never trusted just by filename.
    string SaveNext(int seconds)
    {
        var before = Directory.GetFiles(folder);
        SnapshotStore.Save(runs, Next(seconds), old);
        return Directory.GetFiles(folder).Except(before).Single();
    }
    var corrupt = SaveNext(9);
    File.WriteAllText(corrupt, "{");
    File.AppendAllText(SaveNext(10), new string(' ', 40000));
    var other = SaveNext(11);
    File.WriteAllText(other, File.ReadAllText(other).Replace(old.Id, "EPIC_123"));
    var incomplete = SaveNext(12);
    File.WriteAllText(incomplete, File.ReadAllText(incomplete).Replace("\"fps\"", "\"missing\""));
    var invalid = SaveNext(13);
    File.WriteAllText(invalid, File.ReadAllText(invalid).Replace("52.5", "999"));
    var recovered = SnapshotStore.Save(runs, Next(14), old);
    Check(recovered.Previous?.Reading == Next(8), "Fall back past malformed, oversized, mismatched and invalid readings");
    int count = Directory.GetFiles(folder).Length;
    Parallel.For(0, 5, _ => SnapshotStore.Save(runs, Next(15), old));
    Check(Directory.GetFiles(folder).Length == count + 5 && File.ReadAllText(baselineFile) == text,
        "No overwrite on concurrent saves at identical timestamps");

    foreach (var badReading in new[] { first with { Layer = new string('X', 40000) }, first with { WindowMs = 0 } })
    {
        try { SnapshotStore.Save(runs, badReading, old); throw new Exception("Invalid snapshot accepted"); }
        catch (InvalidDataException) { }
    }
    Check(Directory.GetFiles(folder).Length == count + 5, "Reject invalid or oversized writes without leaving partial data");
}
finally { Directory.Delete(root, true); }

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
    Console.WriteLine("PASS " + description);
}
