using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OdinBench;

internal sealed class ContainerExport
{
    public const string Label = "Export (nicht live)";
    public string Source => Label;
    public IReadOnlyDictionary<string, string> Settings { get; }
    [JsonIgnore] public string Description { get; }

    private ContainerExport(Dictionary<string, string> fields, List<string> parts)
    {
        Settings = fields;
        Description = string.Join("  ·  ", parts);
    }

    public static ContainerExport Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 2 * 1024 * 1024) throw new InvalidDataException();
        using var json = JsonDocument.Parse(stream);
        return Parse(json.RootElement);
    }

    internal static ContainerExport Parse(JsonElement root, bool active = false)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (root.TryGetProperty("wine", out var wine) && wine.ValueKind == JsonValueKind.Object) root = wine;
        var fields = new Dictionary<string, string>();
        var parts = new List<string>();
        void Add(string key, string label, string? value, bool memory = false)
        {
            value = value?.Trim();
            if (value is not { Length: > 0 and <= 64 } || !Regex.IsMatch(value,
                memory ? @"\A[0-9]{1,9}\z" :
                key == "graphicsDriverConfig.version" ? @"\A[A-Za-z0-9][A-Za-z0-9 ._()+×@-]*\z" :
                @"\A[A-Za-z0-9][A-Za-z0-9 ._()+×-]*\z")) return;
            fields[key] = value;
            parts.Add($"{label} {value}");
        }
        static string? Read(JsonElement obj, string key) => obj.TryGetProperty(key, out var item)
            && item.ValueKind is JsonValueKind.String or JsonValueKind.Number ? item.ToString() : null;
        void Config(string name, string label)
        {
            if (!root.TryGetProperty(name, out var config)) return;
            string? Get(string key)
            {
                if (config.ValueKind == JsonValueKind.Object) return Read(config, key);
                if (config.ValueKind != JsonValueKind.String) return null;
                foreach (var pair in config.GetString()!.Split(','))
                {
                    var split = pair.IndexOf('=');
                    if (split > 0 && pair[..split].Trim() == key) return pair[(split + 1)..];
                }
                return null;
            }
            Add(name + ".version", label, Get("version"));
            Add(name + ".maxDeviceMemory", label + " VRAM", Get("maxDeviceMemory"), true);
        }
        Add("screenSize", "Bild", Read(root, "screenSize"));
        Add("wineVersion", "Wine", Read(root, "wineVersion"));
        Add("emulator", "Emu", Read(root, "emulator"));
        Add("fexcoreVersion", "FEX", Read(root, "fexcoreVersion"));
        Add("fexcorePreset", "Preset", Read(root, "fexcorePreset"));
        Config("graphicsDriverConfig", "Treiber");
        Add("dxwrapper", "Wrapper", Read(root, "dxwrapper"));
        Config("dxwrapperConfig", "DX");
        Add("displayServer", "Server", Read(root, "displayServer"));
        if (active && root.TryGetProperty("envVars", out var env) && env.ValueKind == JsonValueKind.String)
        {
            var limit = Regex.Match(env.GetString()!, @"(?:\A|\s)MESA_SHADER_CACHE_MAX_SIZE=([0-9]{1,12}[kKmMgGtT]?)(?=\s|\z)");
            if (limit.Success) Add("MESA_SHADER_CACHE_MAX_SIZE", "Mesa-Cache", limit.Groups[1].Value);
        }
        if (active && root.TryGetProperty("extraData", out var extra) && extra.ValueKind == JsonValueKind.Object)
        {
            void Option(string key, string label)
            {
                if (Read(extra, key) is string value && Regex.IsMatch(value, @"\A[A-Za-z][A-Za-z0-9_.-]{0,31}\z"))
                    Add("extraData." + key, label, value);
            }
            Option("neuralscaleBackend", "Upscaling");
            Option("neuralscaleSync", "NPU-Sync");
            Option("neuralscaleSpoof", "Spoof");
            Option("neuralscalePower", "NPU-Profil");
            if (Read(extra, "neuralscaleUltraPerf") is string ultra && ultra is "0" or "1")
                Add("extraData.neuralscaleUltraPerf", "NPU Ultra Performance", ultra);
            if (Read(extra, "neuralscaleSharpness") is string sharp && Regex.IsMatch(sharp, @"\A(?:[0-9]{1,2}|100)\z"))
                Add("extraData.neuralscaleSharpness", "Schärfe", sharp);
        }
        if (fields.Count == 0) throw new InvalidDataException();
        return new ContainerExport(fields, parts);
    }
}
