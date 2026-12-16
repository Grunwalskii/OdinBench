using System.Text.RegularExpressions;

namespace OdinBench;

// Optional privileged diagnostics must never trust the first connected device.
internal static class DeviceBinding
{
    internal static readonly string Serial = Load();

    private static string Load()
    {
        if (AppContext.GetData("OdinBench.TestDevice") is string fixture && fixture == "TEST-DEVICE-01")
            return fixture;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "odin-device.local.txt");
            using var file = File.OpenRead(path);
            if (file.Length > 256) return "";
            using var reader = new StreamReader(file);
            return Validate(reader.ReadToEnd());
        }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    internal static string Validate(string text) =>
        Regex.IsMatch(text.Trim(), @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,127}\z") ? text.Trim() : "";
}
