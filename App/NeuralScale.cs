using System.Globalization;
using System.Text.RegularExpressions;

namespace OdinBench;

internal sealed record Upscaling
{
    public string State { get; init; } = "unknown";
    public bool? Active { get; init; }
    public bool? Enabled { get; init; }
    public string? SelectedBackend { get; init; }
    public int? SelectedSharpnessPercent { get; init; }
    public string? ControlBackend { get; init; }
    public double? ControlSharpnessPercent { get; init; }
    public string? Backend { get; init; }
    public string? BackendTag { get; init; }
    public string? Processor { get; init; }
    public string? RenderResolution { get; init; }
    public string? OutputResolution { get; init; }
    public double? GpuMs { get; init; }
    public double? HtpMs { get; init; }
    public long? Dispatches { get; init; }
    public double? SharpnessPercent { get; init; }
    public long? TimestampMs { get; init; }
    public long? AgeMs { get; init; }
    public bool Stale { get; init; }

    public Upscaling WithSelection(ContainerSnapshot? snapshot) => this with
    {
        SelectedBackend = snapshot?.Settings.GetValueOrDefault("extraData.neuralscaleBackend"),
        SelectedSharpnessPercent = int.TryParse(snapshot?.Settings.GetValueOrDefault("extraData.neuralscaleSharpness"),
            out int sharpness) ? sharpness : null
    };
}

// Only parsed fields reach the session cache. Never retain a driver string or the source lines.
internal sealed class NeuralScale(Upscaling value, long deviceMs, bool? control = null)
{
    private const int FreshMs = 4500;
    private readonly long received = Environment.TickCount64;
    public static readonly NeuralScale Missing = new(new(), 0);

    public Upscaling At(long? first, long? now)
    {
        if (value.TimestampMs is not long stamp) return value;
        long age = Math.Max(now ?? 0, deviceMs + (Environment.TickCount64 - received)) - stamp;
        if (first == null || now == null || now < first || stamp < first || age > FreshMs || stamp > now + 500)
        {
            // Global files may predate this game. Keep only the last standby indication, never old work.
            return new() { Stale = true, Enabled = control, Active = control == false ? false : null,
                State = control == false ? "disabled" : value.State == "standby" ? "standby" : "unknown",
                AgeMs = age, TimestampMs = stamp, ControlBackend = value.ControlBackend,
                ControlSharpnessPercent = value.ControlSharpnessPercent };
        }
        return value with { AgeMs = age };
    }

    public static NeuralScale Parse(string text)
    {
        if (text.Length > 9216 || text.Contains('\0')) return Missing;
        var lines = text.Replace("\r\n", "\n").TrimEnd().Split('\n');
        if (lines.Length < 4 || lines[0] != "@ctrl" || lines[^2] != "@clock" || lines[^1].Length is not (13 or 19)
            || Number(lines[^1]) == null || Number(lines[^1][..13]) is not long clock || clock < 1_000_000_000_000) return Missing;
        int split = Array.IndexOf(lines, "@status");
        if (split < 1 || split >= lines.Length - 2 || lines.Count(s => s.StartsWith('@')) != 3) return Missing;
        var ctrl = Fields(lines[1..split]);
        var status = Fields(lines[(split + 1)..^2]);
        string? Get(string name) => status.GetValueOrDefault(name);
        var active = Flag(Get("active"));
        var control = Flag(ctrl.GetValueOrDefault("enabled"));
        var enabled = Flag(Get("enabled"));
        var settings = new Upscaling
        {
            ControlBackend = Tag(ctrl.GetValueOrDefault("backend")),
            ControlSharpnessPercent = Sharpness(ctrl.GetValueOrDefault("sharpness")),
            Enabled = control, State = control == false ? "disabled" : "unknown",
            Active = control == false ? false : null
        };
        if (Number(Get("ts_ms")) is not long stamp || stamp < 1_000_000_000_000 || stamp > clock
            || active == null || enabled == null || (control != null && control != enabled)
            || (active == true && (enabled != true || Get("reason") == "standby" || Get("layer") != "1")))
            return new(settings, clock);
        return new(settings with
        {
            State = enabled == false ? "disabled" : active == true ? "active" : "standby",
            Active = active, Enabled = enabled,
            Backend = Tag(Get("backend")), BackendTag = Tag(Get("backend_tag")),
            Processor = active != true ? null : Flag(Get("npu")) switch { true => "NPU / HTP", false => "GPU", _ => null },
            RenderResolution = Size(Get("render")), OutputResolution = Size(Get("output")),
            GpuMs = Number(Get("gpu_us")) / 1000d, HtpMs = Number(Get("htp_us")) / 1000d,
            Dispatches = Number(Get("dispatches")), SharpnessPercent = Sharpness(Get("sharpness")),
            TimestampMs = stamp
        }, clock, control);
    }

    private static Dictionary<string, string> Fields(string[] lines)
    {
        var fields = new Dictionary<string, string>();
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            int i = line.IndexOf('=');
            if (i <= 0 || !fields.TryAdd(line[..i], line[(i + 1)..])) return [];
        }
        return fields;
    }

    private static bool? Flag(string? s) => s switch { "1" => true, "0" => false, _ => null };
    private static long? Number(string? s) => long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : null;
    private static string? Tag(string? s) => s != null && Regex.IsMatch(s, @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,31}\z") ? s : null;
    private static string? Size(string? s) => s != null && Regex.IsMatch(s, @"\A[1-9][0-9]{0,4}x[1-9][0-9]{0,4}\z") ? s : null;
    private static double? Sharpness(string? s) => decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
        out var n) && n is >= 0 and <= 1 ? (double)(100 * n) : null;
}
