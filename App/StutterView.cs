namespace OdinBench;

internal sealed record StutterPage(string[] Folders, int Index, StutterReport? Report, string Message)
{
    internal readonly StutterEvent[] Ranked = Report?.Events.OrderByDescending(e => e.DurationMs).Take(20).ToArray() ?? [];
    public string[] Rows => Ranked.Select((e, i) =>
        $"{i + 1,2}.  {e.RelativeMs / 1000,10:+0.000;-0.000;+0.000} s  {e.DurationMs,9:0.00} ms").ToArray();

    public string Details(int index)
    {
        if (index < 0 || index >= Ranked.Length) return "";
        var e = Ranked[index];
        return $"#{index + 1}   ·   {e.DurationMs:0.00} ms   ·   +{e.RelativeMs / 1000:0.000} s ab erstem Bild\r\n\r\n" +
               $"Einschätzung\r\n{OrMissing(e.Hint)}\r\n\r\n" +
               $"Messwerte\r\n{OrMissing(e.Evidence)}\r\n\r\n" +
               $"Zeitverlauf\r\n{OrMissing(e.Timeline)}";
    }

    private static string OrMissing(string value) => string.IsNullOrWhiteSpace(value) ? "nicht verfügbar" : value.ReplaceLineEndings("\r\n");

    private static string Summary(StutterReport report)
    {
        var counts = report.Intervals > 0
            ? $"{report.Intervals:N0} Intervalle     > 50 ms: {report.Over50:N0}     > 100 ms: {report.Over100:N0}     > 200 ms: {report.Over200:N0}"
            : "Keine auswertbaren Einzelbildintervalle.";
        return $"Spiel: {OrMissing(report.Game)}   ·   {counts}\r\n" +
               $"Abdeckung: {OrMissing(report.Coverage)}\r\nTiefenanalyse: {OrMissing(report.DeepStatus)}";
    }

    public static Task<StutterPage> LoadAsync(string root, string? preferred, Func<string, StutterReport> analyze, bool exact = false) =>
        Task.Run(() =>
        {
            string[] folders = [];
            int index = -1;
            try
            {
                // RunLog prefixes every run name with yyyyMMdd-HHmmss (UTC).
                if (!Directory.Exists(root)) return new([], -1, null, "Noch keine Aufnahmen vorhanden.");
                folders = Directory.EnumerateDirectories(Path.GetFullPath(root))
                    .Where(path => File.Exists(Path.Combine(path, "samples.jsonl")))
                    .OrderDescending(StringComparer.OrdinalIgnoreCase).ToArray();
                if (folders.Length == 0)
                    return new StutterPage([], -1, null, "Keine Aufnahmen mit Messdaten gefunden.");

                var current = string.IsNullOrWhiteSpace(preferred) ? null :
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(preferred));
                index = Math.Max(0, Array.FindIndex(folders, p =>
                    string.Equals(p, current, StringComparison.OrdinalIgnoreCase)));
                if (exact && current != null && !string.Equals(folders[index], current, StringComparison.OrdinalIgnoreCase))
                    return new StutterPage(folders, -1, null, "Aufnahme nicht mehr verfügbar.");
                var report = analyze(folders[index]);
                return new StutterPage(folders, index, report, Summary(report));
            }
            catch (Exception ex)
            {
                return new StutterPage(folders, index, null, exact ? "Analyse nicht möglich." : "Analyse nicht möglich: " + ex.Message);
            }
        });
}

internal sealed class StutterView : Form
{
    internal static Rectangle Fit(Rectangle bounds, Rectangle area)
    {
        int width = Math.Min(bounds.Width, area.Width), height = Math.Min(bounds.Height, area.Height);
        return new Rectangle(Math.Clamp(bounds.X, area.Left, area.Right - width),
            Math.Clamp(bounds.Y, area.Top, area.Bottom - height), width, height);
    }

    private static readonly Color Ink = Color.FromArgb(239, 244, 250);
    private static readonly Color Mint = Color.FromArgb(98, 229, 194);
    private static readonly Color Card = Color.FromArgb(30, 40, 55);
    private readonly ComboBox runs = new()
    {
        Name = "Runs", AccessibleName = "Aufnahme", DropDownStyle = ComboBoxStyle.DropDownList,
        FlatStyle = FlatStyle.Flat, BackColor = Card, ForeColor = Ink, Dock = DockStyle.Fill
    };
    private readonly Button refresh = new()
    {
        Name = "Refresh", Text = "&Aktualisieren", AutoSize = true, FlatStyle = FlatStyle.Flat,
        BackColor = Mint, ForeColor = Color.FromArgb(16, 23, 34), Padding = new Padding(12, 0, 12, 0)
    };
    private readonly TextBox summary = Output("Summary", "Messung und Schwellenwerte");
    private readonly TextBox details = Output("Details", "Einschätzung, Messwerte und Zeitverlauf");
    private readonly ListBox events = new()
    {
        Name = "Top20", AccessibleName = "Längste Intervalle", Dock = DockStyle.Fill, IntegralHeight = false,
        HorizontalScrollbar = true, BorderStyle = BorderStyle.None, BackColor = Card, ForeColor = Ink,
        Font = new Font("Consolas", 11)
    };
    private readonly string root;
    private readonly Func<string, StutterReport> analyze;
    private StutterPage? page;
    private bool loading;

    public StutterView(string root, string? currentFolder, Func<string, StutterReport> analyze)
    {
        this.root = root;
        this.analyze = analyze;
        SuspendLayout();
        Text = "OdinBench  ·  Ruckleranalyse";
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(16, 23, 34);
        ForeColor = Ink;
        Font = new Font("Segoe UI", 11);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1060, 600);
        AutoScroll = true;
        AutoScrollMinSize = new Size(810, 435);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2, RowCount = 5
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 75));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        void Span(Control control, int row)
        {
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 2);
        }
        var bar = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Dock = DockStyle.Fill, AutoSize = true };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.Controls.Add(Caption("Aufnahme · UTC"), 0, 0);
        bar.Controls.Add(runs, 1, 0);
        bar.Controls.Add(refresh, 2, 0);
        Span(bar, 0);
        Span(Pane(summary), 1);
        layout.Controls.Add(Caption("Top 20   ·   Zeit ab erstem Bild / Dauer"), 0, 2);
        layout.Controls.Add(Caption("Ereignisdetails"), 1, 2);
        layout.Controls.Add(Pane(events), 0, 3);
        layout.Controls.Add(Pane(details), 1, 3);
        var note = Caption("Zeitliche Nähe ist kein Nachweis einer Ursache. Aktualisieren liest die Aufnahme erneut.");
        note.ForeColor = Color.FromArgb(163, 179, 199);
        Span(note, 4);
        Controls.Add(layout);
        ResumeLayout();

        Shown += async (_, _) =>
        {
            Bounds = Fit(Bounds, Screen.FromControl(this).WorkingArea);
            await ReloadAsync(currentFolder);
        };
        refresh.Click += async (_, _) => await ReloadAsync(SelectedFolder());
        runs.SelectionChangeCommitted += async (_, _) => await ReloadAsync(SelectedFolder());
        events.SelectedIndexChanged += (_, _) => details.Text = page?.Details(events.SelectedIndex) ?? "";
    }

    private static Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Mint, Margin = new Padding(4, 6, 8, 6)
    };

    private static TextBox Output(string name, string title) => new()
    {
        Name = name, AccessibleName = title, Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical, WordWrap = true, BorderStyle = BorderStyle.None, BackColor = Card, ForeColor = Ink
    };

    private static Panel Pane(Control child) => new()
    {
        BackColor = Card, Dock = DockStyle.Fill, Padding = new Padding(10), Controls = { child }
    };

    private string? SelectedFolder() => runs.SelectedIndex >= 0 ? page?.Folders[runs.SelectedIndex] : null;

    private async Task ReloadAsync(string? preferred)
    {
        if (loading) return;
        loading = true;
        runs.Enabled = refresh.Enabled = false;
        summary.ForeColor = Mint;
        summary.Text = "Aufnahmen werden ausgewertet …";
        events.Items.Clear();
        details.Clear();
        var result = await StutterPage.LoadAsync(root, preferred, analyze);
        if (IsDisposed || Disposing) return;

        page = result;
        runs.BeginUpdate();
        try
        {
            runs.Items.Clear();
            foreach (string folder in result.Folders) runs.Items.Add(Path.GetFileName(folder));
            runs.SelectedIndex = result.Index;
        }
        finally { runs.EndUpdate(); }
        summary.ForeColor = result.Report == null ? Color.FromArgb(255, 142, 128) : Ink;
        summary.Text = result.Message;
        events.Items.AddRange(result.Rows);
        if (events.Items.Count > 0) events.SelectedIndex = 0;
        else if (result.Report != null) details.Text = "Keine Einzelereignisse verfügbar.";
        runs.Enabled = result.Folders.Length > 0;
        refresh.Enabled = true;
        loading = false;
    }
}