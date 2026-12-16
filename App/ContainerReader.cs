using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OdinBench;

internal sealed record ContainerSnapshot(string Id, IReadOnlyDictionary<string, string> Settings)
{
    public long? MesaCacheKiB { get; init; }
    public string Source => "GameNative · aktive .container bei Start (OdinRoot)";
}

// Only the application entry point opts into the real transport.
internal sealed class ContainerReader(Func<string, CancellationToken, Task<string>> read)
{
    internal static readonly string Trusted = DeviceBinding.Serial;
    private const int Limit = 262144;
    private ContainerReader? SettingsReader { get; init; }
    public static ContainerReader Device() => new((serial, token) => ReadDeviceAsync(serial, false, token))
    {
        SettingsReader = new((serial, token) => ReadDeviceAsync(serial, false, token, settingsOnly: true))
    };
    public Task<ContainerSnapshot?> ReadSettingsAsync(string serial, string exe, CancellationToken token) =>
        (SettingsReader ?? this).ReadAsync(serial, exe, token);
    public static Task<string> ReadScalingAsync(CancellationToken token) => ReadDeviceAsync(Trusted, true, token);

    public async Task<ContainerSnapshot?> ReadAsync(string serial, string exe, CancellationToken token)
    {
        if (Trusted.Length == 0 || serial != Trusted || token.IsCancellationRequested || string.IsNullOrWhiteSpace(exe)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var text = await read(serial, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            int split = text.IndexOf('\n');
            if (split < 1 || split > 40 || Encoding.UTF8.GetByteCount(text) > Limit) return null;
            var id = text[..split].TrimEnd('\r');
            if (!Regex.IsMatch(id, @"\A(?:CUSTOM_GAME_|STEAM_|GOG_|EPIC_)?[0-9]{1,20}\z")) return null;
            long? mesaKiB = null;
            if (text.AsSpan(split + 1).StartsWith("@mesa ", StringComparison.Ordinal))
            {
                int start = split + 7;
                split = text.IndexOf('\n', start);
                if (split < 0) return null;
                var size = text[start..split].TrimEnd('\r');
                if (long.TryParse(size, System.Globalization.NumberStyles.None, null, out var kib)) mesaKiB = kib;
            }
            using var json = JsonDocument.Parse(text.AsMemory(split + 1));
            var root = json.RootElement;
            if (!root.TryGetProperty("executablePath", out var path) || path.GetString() is not string value
                || !string.Equals(Path.GetFileName(value.Replace('\\', '/')), exe, StringComparison.OrdinalIgnoreCase)) return null;
            return new(id, ContainerExport.Parse(root, active: true).Settings) { MesaCacheKiB = mesaKiB };
        }
        catch (Exception) { return null; } // Optional source: never propagate config, stderr or helper errors.
    }

    // Accept only a direct child. Pin the opened file and verify its physical path before reading.
    // Android may alias /data/user/0 to /data/data; no redirects beneath that boundary.
    private const string OpenActive = """
        cd -P /data/user/0 || exit 1
        home="$(pwd -P)/app.gamenative/files/imagefs_shared/home"
        cd -P "$home" && [ "$(pwd -P)" = "$home" ] || exit 1
        link=$(readlink xuser) || exit 1
        dir=${link#./}
        case "$dir" in xuser-*) id=${dir#xuser-} ;; *) exit 1 ;; esac
        case "$id" in CUSTOM_GAME_*) n=${id#CUSTOM_GAME_} ;; STEAM_*|GOG_*|EPIC_*) n=${id#*_} ;; *) n=$id ;; esac
        case "$n" in ''|*[!0-9]*) exit 1 ;; esac
        [ "${#n}" -le 20 ] && [ ! -L "$dir" ] && [ "$(readlink -f xuser)" = "$home/$dir" ] || exit 1
        cd -P "$dir" && [ "$(pwd -P)" = "$home/$dir" ] || exit 1
        [ ! -L .container ] && [ -f .container ] || exit 1
        exec 3<.container || exit 1
        [ -f /proc/self/fd/3 ] && [ "$(readlink /proc/self/fd/0 <&3)" = "$home/$dir/.container" ] || exit 1
        printf '%s\n' "$id" || exit 1
        """;

    private const string ReadMesa = """
        mesa_kib() (
          [ ! -L .cache ] && cd -P .cache && [ "$(pwd -P)" = "$home/$dir/.cache" ] || exit 1
          total=
          for cache in mesa_shader_cache mesa_shader_cache_db; do
            [ ! -L "$cache" ] || exit 1
            [ -e "$cache" ] || continue
            [ -d "$cache" ] || exit 1
            usage=$(du -sk "$cache") || exit 1
            kib=${usage%%[!0-9]*}
            [ -n "$kib" ] || exit 1
            total=$(( ${total:-0} + kib ))
          done
          [ -n "$total" ] && printf '%s' "$total"
        )
        size=$(mesa_kib 2>/dev/null) || size=-
        printf '@mesa %s\n' "$size" || exit 1
        """;

    private const string FinishActive = """
        head -c 262145 <&3 || exit 1
        [ "$(readlink "$home/xuser")" = "$link" ]
        """;

    // No interpolation from the device, container, executable or caller into the command.
    private const string ReadScaling = """
        cd -P /data/user/0 || exit 1
        dir="$(pwd -P)/app.gamenative/files/neuralscale"
        cd -P "$dir" && [ "$(pwd -P)" = "$dir" ] || exit 1
        for name in ctrl status; do
          printf '@%s\n' "$name"
          [ ! -L "$name" ] || exit 1
          [ -e "$name" ] || continue
          [ -f "$name" ] || exit 1
          exec 3<"$name" || exit 1
          [ -f /proc/self/fd/3 ] && [ "$(readlink /proc/self/fd/0 <&3)" = "$dir/$name" ] || exit 1
          [ "$(stat -Lc %s /proc/self/fd/0 <&3)" -le 4096 ] || exit 1
          head -c 4097 <&3 || exit 1
          exec 3<&-
          printf '\n'
        done
        echo @clock
        date +%s%N
        """;

    internal static ProcessStartInfo StartInfo(bool scaling = false, bool settingsOnly = false)
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var info = new ProcessStartInfo("python") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(Path.Combine(documents, "OdinRoot", "odin-root.py"));
        string active = OpenActive + "\n" + (settingsOnly ? "" : ReadMesa + "\n") + FinishActive;
        info.ArgumentList.Add((scaling ? ReadScaling : active).Replace("\r", ""));
        info.Environment["ODIN_SERIAL"] = Trusted;
        return info;
    }

    private static async Task<string> ReadDeviceAsync(string serial, bool scaling, CancellationToken token, bool settingsOnly = false)
    {
        var info = StartInfo(scaling, settingsOnly);
        if (Trusted.Length == 0 || serial != Trusted || Environment.GetEnvironmentVariable("ODIN_FAKE") != null
            || !Path.IsPathFullyQualified(info.ArgumentList[0]) || !File.Exists(info.ArgumentList[0])) return "";
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info)!;
        void Kill()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception) { }
        }
        using var cancel = token.Register(Kill);
        async Task<byte[]> Limited(Stream stream, int limit)
        {
            var buffer = new byte[limit + 1];
            int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token);
            if (length > limit) { Kill(); throw new InvalidDataException(); }
            return buffer[..length];
        }
        var stdout = Limited(process.StandardOutput.BaseStream, scaling ? 9216 : Limit);
        var stderr = Limited(process.StandardError.BaseStream, 4096);
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token));
        return process.ExitCode == 0 ? new UTF8Encoding(false, true).GetString(await stdout) : "";
    }
}