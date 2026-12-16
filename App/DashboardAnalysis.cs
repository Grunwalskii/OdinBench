namespace OdinBench;

internal sealed partial class MainForm
{
    private ComboBox runs = null!, events = null!;
    private StutterChart chart = null!;
    private StutterPage? page;
    private string? selectedRun;
    private double? inspected;
    private bool filling, readingAnalysis, pending, changed;
    private int revision;
    private long nextRead;
    private sealed record Choice(string Folder, string Caption)
    {
        public override string ToString() => Caption;
    }

    private void InitializeAnalysis()
    {
        ComboBox Selector(string key, string title, int x, int y, int w)
        {
            var box = new ComboBox
            {
                Name = key, AccessibleName = title, DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat, BackColor = Card, ForeColor = Ink,
                Font = new Font("Segoe UI", 11), Bounds = new Rectangle(x, y, w, 36), MaxDropDownItems = 20
            };
            Controls.Add(box);
            return box;
        }
        Title("AnalysisTitle", "Ruckleranalyse", 1196, 90, 214);
        runs = Selector("Runs", "Aufnahme · UTC", 1420, 97, 440);
        Caption("Summary", "", 1204, 134, 648, 30, 10.5f, Muted);

        Label Tile(string key, string text, int x, int y, int width, int height, float size, Color color, bool bold = false)
        {
            var label = Caption(key, text, x, y, width, height, size, color, bold);
            label.BackColor = Card;
            label.TextAlign = ContentAlignment.MiddleCenter;
            return label;
        }
        Tile("WorstTitle", "Längste Bildzeit", 1196, 166, 244, 24, 10, Muted);
        Tile("Worst", "—", 1196, 190, 244, 32, 18, Ink, true);
        Tile("WorstTime", "—", 1196, 222, 244, 24, 10, Muted);
        foreach (var (threshold, x) in new[] { (50, 1448), (100, 1588), (200, 1728) })
        {
            Tile($"Over{threshold}Title", $"Über {threshold} ms", x, 166, 132, 34, 10.5f, Muted);
            Tile($"Over{threshold}", "—", x, 200, 132, 46, 16, Ink, true);
        }
        Caption("EventTitle", "Bild auswählen", 1204, 250, 182, 38, 11, Ink, true);
        events = Selector("Events", "Bild · Ende ab erstem Bild und Dauer", 1392, 256, 468);
        var headline = Tile("Hint", "", 1196, 294, 664, 44, 15, Mint, true);
        var explanation = Tile("Explanation", "", 1196, 338, 664, 78, 12, Ink);
        foreach (var label in new[] { headline, explanation })
        {
            label.Padding = new Padding(14, 0, 14, 0);
            label.TextAlign = ContentAlignment.MiddleLeft;
        }
        explanation.TextAlign = ContentAlignment.TopLeft;
        chart = new StutterChart { Bounds = new Rectangle(1196, 426, 664, 438) };
        Controls.Add(chart);
        var threads = Tile("Threads", "", 1196, 864, 664, 42, 10.5f, Muted);
        threads.Padding = new Padding(12, 0, 12, 0);
        threads.TextAlign = ContentAlignment.MiddleLeft;
        Caption("Caveat", "Zeitliche Nähe beweist keine Ursache.    ·    —  kein Messwert    ·    Skala je Zeile", 1204, 908, 648, 40, 10.5f, Muted);
        runs.SelectedIndexChanged += (_, _) =>
        {
            if (!filling && runs.SelectedItem is Choice choice) SelectRun(choice.Folder);
        };
        events.SelectedIndexChanged += (_, _) =>
        {
            if (filling) return;
            inspected = events.SelectedIndex > 0 ? page?.Ranked[events.SelectedIndex].RelativeMs : null;
            ShowEvent();
        };
        Shown += (_, _) => SelectRun(null);
        timer.Tick += (_, _) =>
        {
            if (changed && !readingAnalysis && selectedRun == currentFolder && clock.ElapsedMilliseconds >= nextRead)
                RequestAnalysis();
        };
    }

    private void SelectRun(string? folder)
    {
        selectedRun = folder;
        inspected = null;
        page = null;
        events.Items.Clear();
        ShowEvent();
        ShowSummary();
        RequestAnalysis();
    }

    // All state lives on the UI thread. Forced reads (start, selection, stop) supersede
    // outstanding work. Ordinary samples only dirty the next timer slot.
    private async void RequestAnalysis()
    {
        revision++;
        pending = true;
        if (readingAnalysis) return;
        readingAnalysis = true;
        try
        {
            while (pending && !IsDisposed && !Disposing)
            {
                pending = changed = false;
                int ticket = revision;
                var result = await StutterPage.LoadAsync(root, selectedRun, StutterAnalyzer.Analyze, exact: true);
                nextRead = clock.ElapsedMilliseconds + 3000;
                // Don't collapse a list under the pointer or repeat the disk read while it is open.
                while (ticket == revision && !IsDisposed && !Disposing && (events.DroppedDown || runs.DroppedDown))
                    await Task.Delay(150);
                if (ticket != revision || IsDisposed || Disposing) continue;
                page = result;
                selectedRun = result.Index < 0 ? null : result.Folders[result.Index];
                filling = true;
                try
                {
                    runs.BeginUpdate();
                    events.BeginUpdate();
                    runs.Items.Clear();
                    foreach (string folder in result.Folders)
                    {
                        string label = Path.GetFileName(folder);
                        if (label.Length >= 15 && DateTime.TryParseExact(label[..15], "yyyyMMdd-HHmmss",
                            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var time))
                            label = $"{time:dd.MM.yyyy   HH:mm:ss} UTC";
                        runs.Items.Add(new Choice(folder, (folder == currentFolder ? "Aktuell" : "Archiv") + "   ·   " + label));
                    }
                    runs.SelectedIndex = result.Index;
                    ShowSummary();
                    events.Items.Clear();
                    foreach (var e in result.Ranked)
                    {
                        string rank = events.Items.Count == 0 ? "Automatisch · längstes Bild" : $"Rang {events.Items.Count + 1}";
                        events.Items.Add($"{rank}    ·    {EndTime(e)}    ·    {e.DurationMs:0.00} ms");
                    }
                    int index = Array.FindIndex(result.Ranked, e => e.RelativeMs == inspected);
                    if (index < 0) inspected = null;
                    if (events.Items.Count > 0) events.SelectedIndex = Math.Max(0, index);
                }
                finally { events.EndUpdate(); runs.EndUpdate(); filling = false; }
                ShowEvent();
            }
        }
        finally { readingAnalysis = false; }
    }

    private static string EndTime(StutterEvent item)
    {
        long ms = (long)Math.Round(item.RelativeMs);
        return $"{ms / 60000}:{ms / 1000 % 60:00}.{ms % 1000:000}";
    }

    private void ShowSummary()
    {
        var report = page?.Report;
        var peak = page?.Ranked.FirstOrDefault();
        Controls["Summary"]!.Text = report == null ? page?.Message ?? "Aufnahme wird ausgewertet …"
            : $"{report.Game}   ·   {report.Intervals:N0} Bildzeiten" + (report.Coverage.Contains("GameNative") ? "   ·   GameNative-Fenster ausgenommen" : "");
        var worst = Controls["Worst"]!;
        worst.Text = peak == null ? "—" : $"{peak.DurationMs:0.00} ms";
        worst.ForeColor = peak?.DurationMs > 50 ? Coral : Ink;
        Controls["WorstTime"]!.Text = peak == null ? "—" : $"{EndTime(peak)} nach dem ersten Bild";
        Controls["Over50"]!.Text = peak == null ? "—" : report!.Over50.ToString("N0");
        Controls["Over100"]!.Text = peak == null ? "—" : report!.Over100.ToString("N0");
        Controls["Over200"]!.Text = peak == null ? "—" : report!.Over200.ToString("N0");
    }

    private void ShowEvent()
    {
        int index = events.SelectedIndex;
        var item = index < 0 ? null : page?.Ranked[index];
        bool sensors = page?.Report?.Coverage.Contains("Nur Sensoren") == true;
        Controls["Hint"]!.Text = item?.Headline ?? (page switch
        {
            null => "Auswertung läuft …",
            { Report: null } => "Keine Messdaten",
            _ when item != null => "Keine klare Ursache",
            _ when sensors => "Nur Sensordaten",
            _ => "Keine einzelnen Bildzeiten"
        });
        Controls["Explanation"]!.Text = item?.Explanation ?? (item != null ? "Für dieses Bild liegt keine Einschätzung vor."
            : page?.Report == null ? "Starte eine Messung oder wähle eine Aufnahme aus."
            : "Ohne zwei aufeinanderfolgende Bilder lässt sich kein Ruckler messen.");
        var window = item?.During;
        Controls["Threads"]!.Text = window?.ThreadName is { Length: > 0 } name && window.ThreadWaitMs is double wait
            ? $"Am längsten auf die CPU gewartet:  {name}   ·   {wait:0.##} ms"
            : "Keine Thread-Daten für dieses Messfenster.";
        chart.Display(item);
    }
}
