using System.Text.RegularExpressions;

namespace OdinBench;

internal sealed partial class MainForm
{
    private CancellationTokenSource? pendingSnapshot;
    private readonly ToolTip snapshotTip = new() { AutoPopDelay = 20000, ShowAlways = true };

    private void InitializeManualSnapshot(Func<CancellationToken, Task<SnapshotReading>>? take,
        Func<string, SnapshotReading, ContainerSnapshot?, SnapshotComparison> save)
    {
        var button = ActionButton("ManualSnapshot", "Snapshot · 1 s", 622, 33, 158, 48, Card, Mint);
        var result = Caption("SnapshotResult", "FPS, CPU und GPU für eine Sekunde messen", 794, 30, 662, 26, 10.5f, Ink, true);
        var changes = Caption("SnapshotChanges", "Vergleich mit dem vorigen Snapshot · unabhängig von der Aufnahme", 794, 56, 662, 25, 10, Muted);
        button.Enabled = take != null;
        if (take == null) return;

        button.Click += async (_, _) =>
        {
            if (closing || pendingSnapshot != null) return;
            using var request = new CancellationTokenSource();
            pendingSnapshot = request;
            button.Enabled = false;
            result.ForeColor = Ink;
            result.Text = "Snapshot wird gemessen …";
            changes.Text = "";
            changes.AccessibleDescription = null;
            snapshotTip.RemoveAll();
            bool saving = false;
            try
            {
                var comparison = await Task.Run(async () =>
                {
                    var reading = await take(request.Token);
                    var config = reader == null ? null : await reader.ReadSettingsAsync(reading.Serial, Exe(reading), request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    saving = true;
                    return save(root, reading, config);
                });
                ShowManualSnapshot(comparison, result, changes);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception)
            {
                result.ForeColor = Coral;
                result.Text = saving ? "Snapshot · Speichern fehlgeschlagen" : "Snapshot · Messung fehlgeschlagen";
                changes.Text = saving ? "Zugriff auf den Dokumente-Ordner prüfen." :
                    "USB-Verbindung prüfen und das Spiel mit laufender Bildausgabe im Vordergrund lassen.";
            }
            finally
            {
                pendingSnapshot = null;
                button.Enabled = !closing;
                if (closing && active == null) Close();
            }
        };
    }

    private void ShowManualSnapshot(SnapshotComparison comparison, Label result, Label changes)
    {
        var value = comparison.Current.Reading;
        var prior = comparison.Previous?.Reading;
        result.Text = $"{value.StartedUtc.ToLocalTime():HH:mm:ss}  ·  {value.Fps:0.#} FPS{Delta(value.Fps, prior?.Fps)}" +
            $"    CPU {Usage(value.CpuPercent, prior?.CpuPercent)}    GPU {Usage(value.GpuPercent, prior?.GpuPercent)}    {Exe(value)}";
        var lines = comparison.Changes.OrderByDescending(c => c.StartsWith("Treiber:", StringComparison.OrdinalIgnoreCase)).ToArray();
        changes.Text = comparison.Current.Container == null ? "Container unbekannt · kein Vergleich möglich" :
            prior == null ? "Kein Vergleich · noch kein passender Snapshot" :
            lines.Length == 0 ? "Keine Änderung bei vergleichbaren Einstellungen erkannt" :
            lines[0] + (lines.Length > 1 ? $"   ·   +{lines.Length - 1} weitere" : "");
        var details = value.Game + " · " + (prior == null ? changes.Text :
            $"gegenüber {prior.StartedUtc.ToLocalTime():g} · Pp. = Prozentpunkte") +
            (lines.Length == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, lines));
        changes.AccessibleDescription = details;
        snapshotTip.SetToolTip(changes, details);
        snapshotTip.SetToolTip(result, details);
    }

    private static string Usage(double? current, double? previous) =>
        current == null ? "—" : $"{current:0.#} %{Delta(current, previous, " Pp.")}";

    private static string Delta(double? current, double? previous, string unit = "") =>
        current - previous is double delta ? $" ({delta:+0.#;−0.#;0}{unit})" : "";

    private static string Exe(SnapshotReading reading) => Path.GetFileName(Regex.Replace(reading.Game, @" \(PID [0-9]+\)\z", ""));
}
