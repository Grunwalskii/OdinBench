using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using System.Text.RegularExpressions;

namespace OdinBench;

internal sealed record SavedSnapshot(SnapshotReading Reading, ContainerSnapshot? Container);
internal sealed record SnapshotComparison(SavedSnapshot Current, SavedSnapshot? Previous, string[] Changes);

internal static class SnapshotStore
{
    private const int MaxBytes = 32 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        IgnoreReadOnlyProperties = true, MaxDepth = 8,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    private sealed record Document(SnapshotReading Reading, ContainerSnapshot? Container,
        string? PreviousFile, Deltas? Deltas, string[]? Changes);
    private sealed record Deltas(double Fps, double? CpuPercentagePoints, double? GpuPercentagePoints);

    private static readonly (string Key, string Label)[] Fields =
    [
        ("graphicsDriverConfig.version", "Treiber"), ("dxwrapper", "DX-Wrapper"),
        ("dxwrapperConfig.version", "Wrapper-Version"), ("fexcoreVersion", "FEX-Version"),
        ("fexcorePreset", "FEX-Preset"), ("screenSize", "Auflösung"),
        ("extraData.neuralscaleBackend", "Upscaler"), ("extraData.neuralscaleSharpness", "Schärfe"),
        ("extraData.neuralscaleSync", "NPU-Sync"), ("extraData.neuralscaleSpoof", "Spoof"),
        ("extraData.neuralscalePower", "NPU-Profil"), ("extraData.neuralscaleUltraPerf", "Ultra Performance"),
        ("graphicsDriverConfig.maxDeviceMemory", "Treiber-VRAM"), ("dxwrapperConfig.maxDeviceMemory", "Wrapper-VRAM"),
        ("wineVersion", "Wine"), ("emulator", "Emulator"), ("displayServer", "Anzeigeserver")
    ];

    // Reconstruct just the known fields to apply the same value checks to disk history as to live data.
    private static ContainerSnapshot? Filter(ContainerSnapshot? container)
    {
        if (container?.Id is not { Length: <= 32 } || container.Settings == null ||
            !Regex.IsMatch(container.Id, @"\A(?:CUSTOM_GAME_|STEAM_|GOG_|EPIC_)?[0-9]{1,20}\z")) return null;
        var root = new JsonObject();
        foreach (var (key, _) in Fields)
        {
            if (container.Settings.GetValueOrDefault(key) is not { Length: > 0 and <= 64 } value) continue;
            int dot = key.IndexOf('.');
            if (dot < 0) root[key] = value;
            else
            {
                var group = root[key[..dot]] ??= new JsonObject();
                group[key[(dot + 1)..]] = value;
            }
        }
        try { return new(container.Id, ContainerExport.Parse(JsonSerializer.SerializeToElement(root), active: true).Settings); }
        catch (InvalidDataException) { return null; }
    }

    private static string? Display(string key, string? value)
    {
        if (value == null || value.ToLowerInvariant() is "unknown" or "unbekannt" or "null" or "unavailable"
            or "nicht gemeldet" or "nicht verfügbar" or "undefined") return null;
        return key switch
        {
            "extraData.neuralscaleSharpness" => value + " %",
            "extraData.neuralscaleUltraPerf" => value == "1" ? "Ein" : "Aus",
            "extraData.neuralscaleBackend" => value.ToLowerInvariant() switch
            {
                "fsr3_gpu" => "FSR 3 GPU", "fsr4_0_npu" => "FSR 4.0 NPU", "sgsr2_gpu" => "SGSR 2 GPU",
                "fsr4_1_lite_gpu" => "FSR 4.1 Lite GPU", "fsr4_1_full_gpu" => "FSR 4.1 Full GPU",
                "fsr4_1_lite_npu" => "FSR 4.1 Lite NPU", "fsr4_1_full_npu" => "FSR 4.1 Full NPU",
                "off" => "Aus", "auto" => "Auto", _ => value
            },
            _ => value
        };
    }

    private static string[]? Compare(ContainerSnapshot? previous, ContainerSnapshot? current)
    {
        if (previous == null || current == null) return null;
        var changes = new List<string>();
        bool comparable = false;
        foreach (var (key, label) in Fields)
        {
            string? before = Display(key, previous.Settings.GetValueOrDefault(key));
            string? after = Display(key, current.Settings.GetValueOrDefault(key));
            if (before == null || after == null) continue;
            comparable = true;
            if (before != after) changes.Add($"{label}: {before} → {after}");
        }
        return comparable ? changes.ToArray() : null;
    }

    private static string Exe(string game) => Regex.Replace(game, @" \(PID [0-9]+\)\z", "").ToUpperInvariant();

    private static bool Valid(SnapshotReading r) => r.StartedUtc != default && r.WindowMs == 1000
        && r.Frames > 0 && double.IsFinite(r.Fps) && r.Fps > 0
        && r.CpuPercent is null or (>= 0 and <= 100) && r.GpuPercent is null or (>= 0 and <= 100)
        && !string.IsNullOrWhiteSpace(r.Layer) && r.Layer.Length <= 1024
        && !string.IsNullOrWhiteSpace(r.Serial) && r.Serial.Length <= 256
        && !string.IsNullOrWhiteSpace(r.Game) && r.Game.Length <= 512;

    private static (SavedSnapshot? Previous, string? Name) FindPrevious(string folder, string key, SavedSnapshot current)
    {
        if (current.Container == null) return default;
        // Bound both the retained names and the number of files parsed, even with years of history.
        var recent = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(folder, $"*-{key}-*.json"))
        {
            recent.Add(path);
            if (recent.Count > 16) recent.Remove(recent.Min!);
        }
        foreach (var path in recent.Reverse())
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                using var input = File.OpenRead(path);
                if (input.Length > MaxBytes) continue;
                var saved = JsonSerializer.Deserialize<SavedSnapshot>(input, Json);
                if (saved?.Reading is not { } prior || !Valid(prior) || prior.Serial != current.Reading.Serial
                    || Exe(prior.Game) != Exe(current.Reading.Game) || prior.StartedUtc > current.Reading.StartedUtc
                    || Filter(saved.Container) is not { } container || container.Id != current.Container.Id) continue;
                return (new(prior, container), Path.GetFileName(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return default;
    }

    public static SnapshotComparison Save(string runsRoot, SnapshotReading reading, ContainerSnapshot? container)
    {
        if (!Valid(reading)) throw new InvalidDataException("Ungültiger Snapshot.");
        var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(Path.GetFullPath(runsRoot)))
            ?? throw new ArgumentException(nameof(runsRoot));
        string folder = Directory.CreateDirectory(Path.Combine(parent.FullName, "Snapshots")).FullName;
        container = Filter(container);
        var current = new SavedSnapshot(reading, container);
        var identity = JsonSerializer.SerializeToUtf8Bytes(new[] { reading.Serial, Exe(reading.Game), container?.Id });
        string key = Convert.ToHexString(SHA256.HashData(identity))[..16];
        var (previous, name) = FindPrevious(folder, key, current);
        var deltas = previous == null ? null : new Deltas(reading.Fps - previous.Reading.Fps,
            reading.CpuPercent - previous.Reading.CpuPercent, reading.GpuPercent - previous.Reading.GpuPercent);
        var changes = Compare(previous?.Container, container);
        var json = JsonSerializer.SerializeToUtf8Bytes(new Document(reading, container, name, deltas, changes), Json);
        if (json.Length > MaxBytes) throw new InvalidDataException("Snapshot zu groß.");
        string stamp = reading.StartedUtc.UtcDateTime.ToString("yyyyMMdd-HHmmss-fffffff", System.Globalization.CultureInfo.InvariantCulture);
        string file = Path.Combine(folder, $"{stamp}-{key}-{Guid.NewGuid():N}.json");
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(json);
        return new(current, previous, changes ?? []);
    }
}
