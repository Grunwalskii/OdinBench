# OdinBench

![OdinBench dashboard comparing GameNative FPS with presented frames, live frame times and stutter analysis](docs/odinbench.png)

*Windows dashboard with simulated data. The interface is currently in German.*

**OdinBench** measures frame pacing and system load on Android handhelds running Windows games through GameNative. Compare the FPS reported by GameNative with the frames Android actually presents, then inspect what happened around a hitch.

[Download OdinBench.exe for Windows x64](https://github.com/Grunwalskii/OdinBench/releases/latest/download/OdinBench.exe) · [Release notes](https://github.com/Grunwalskii/OdinBench/releases) · [Deutsche Anleitung](docs/README.de.md)

## Quick start

1. Install the [.NET 8 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) and [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools). Add the directory containing `adb.exe` to your `PATH`.
2. Enable USB debugging, connect one handheld and authorize the PC. Check that `adb devices` lists it as `device`.
3. Launch a game in GameNative, then open `OdinBench.exe` and click **Start**. Click **Stopp** to finish and save the run. No root access is required for basic capture.
4. For a quick comparison, click **Snapshot · 1 s** in the same scene before and after a settings change. A snapshot does not start a full recording.

## Reading the dashboard

- **GameNative vs. Bildausgabe:** The top row compares reported FPS with presented FPS over roughly two seconds. The chart shows individual frame intervals. A stable average can hide uneven delivery. This is not an input latency measurement.
- **FPS-Statistik and Top 20:** Inspect 1% and 0.1% lows, P99 and P99.9 frame times, long frames over 50, 100 and 200 ms, and the 20 longest intervals with timestamps.
- **Ruckleranalyse:** Compare CPU and GPU load, allocation changes, disk reads and memory pressure before, during and after a slow frame. These are correlations over sampling windows, not proof of a cause.
- **System telemetry:** View CPU frequency groups, GPU clock, utilization, temperatures, memory and swap. GPU allocations can share system memory; do not add them to RAM usage.
- **Container and Upscaling:** When available, see selected settings separately from confirmed runtime activity. The panel does not infer a game's internal rendering resolution from the display size.

OdinBench targets AYN Odin handhelds. Available counters depend on the Android build, driver and permissions. When SurfaceFlinger does not provide usable presentation timestamps, OdinBench falls back to fresh GameNative statistics or sensor-only capture. Window averages are never used to invent individual frame times or percentile lows.

## Local data and optional features

Runs are saved to `Documents\OdinBench\Runs` as `samples.jsonl` and `summary.json`. Optional deep capture adds `deep.jsonl`. Manual comparisons are stored in `Documents\OdinBench\Snapshots`. **Check these files before sharing:** snapshots can include your device serial, and recordings can contain game names, settings and process details.

For optional device-specific features, put the authorized USB serial from `adb devices` on a single line in `odin-device.local.txt` next to the executable. Leave this file absent for basic use. The optional **Tiefenanalyse** checkbox enables extra process and thread sampling. Reading protected container settings, NeuralScale status and process I/O also requires an existing trusted OdinRoot installation and Python. The external helper is not bundled. Do not install a helper from an untrusted source.

## Build and test

Use the .NET 8 SDK on Windows. From the repository root:

```powershell
dotnet build App -c Release
dotnet publish App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o publish
```

Run the offline checks without connecting a handheld:

```powershell
foreach ($project in 'CaptureTests','AppTests','PacingTests','SnapshotTests/Store','StutterTests/Analysis','StutterTests/Deep','StutterTests/View') {
    dotnet run --project $project -c Release
    if ($LASTEXITCODE) { throw "Failed: $project" }
}
```
