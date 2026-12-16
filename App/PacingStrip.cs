namespace OdinBench;

internal sealed partial class MainForm
{
    private Label pacingState = null!, reportedFps = null!, presentedFps = null!;
    private Label pacingDelta = null!, pacingRhythm = null!, pacingOver50 = null!;

    private readonly IntervalTrace pacingTrace = new();

    private void InitializePacing()
    {
        // Reserve one band below the header. FitDashboard scales this design once per resize.
        static int Y(int y) => 202 + (int)Math.Round((y - 90) * 746d / 858);
        foreach (Control c in Controls)
        {
            if (c.Top < 90) continue;
            c.Bounds = Rectangle.FromLTRB(c.Left, Y(c.Top), c.Right, Y(c.Bottom));
            if (c.Name == "Snapshot") c.Height = Y(474) - c.Top; // All 14 lines, including Mesa.
            if (c is TextBox || c.Name is "Worst" or "Explanation" or "Chart" or "Caveat" or "Threads")
            {
                var old = c.Font;
                float size = c.Name switch
                {
                    "Snapshot" or "Upscaling" => 10f,
                    "Worst" => 14.5f,
                    _ => old.SizeInPoints * .9f
                };
                c.Font = new Font(old.FontFamily, size, old.Style);
                old.Dispose();
            }
        }

        Label Tile(string name, string title, int x, int width, float size, Color ink, Color background)
        {
            var key = Caption(name + "Title", title, x, 90, width, 34, 11, Muted, true);
            var value = Caption(name, "—", x, 124, width, 68, size, ink, true);
            key.BackColor = value.BackColor = background;
            key.TextAlign = value.TextAlign = ContentAlignment.MiddleCenter;
            key.Padding = new Padding(0, 6, 0, 0);
            value.Padding = new Padding(0, 0, 0, 8);
            return value;
        }

        var focus = Color.FromArgb(22, 57, 61);
        pacingState = Caption("PacingState", "Bereit", 20, 90, 130, 52, 13, Mint, true);
        var span = Caption("PacingWindow", "≈ 2 s", 20, 142, 130, 50, 16, Ink, true);
        pacingState.BackColor = span.BackColor = focus;
        pacingState.TextAlign = span.TextAlign = ContentAlignment.MiddleCenter;
        pacingState.Padding = new Padding(0, 14, 0, 0);
        span.Padding = new Padding(0, 0, 0, 14);
        reportedFps = Tile("ReportedFps", "GameNative · FPS", 150, 178, 26, Ink, Card);
        presentedFps = Tile("PresentedFps", "Bildausgabe · FPS", 328, 210, 33, Mint, focus);
        pacingDelta = Tile("PacingDelta", "Differenz · FPS", 538, 178, 24, Muted, Card);
        pacingTrace.Bounds = new Rectangle(732, 90, 700, 102);
        Controls.Add(pacingTrace);
        pacingRhythm = Tile("PacingRhythm", "Bildrhythmus", 1432, 252, 18, Muted, Card);
        pacingOver50 = Tile("PacingOver50", "Über 50 ms", 1684, 176, 21, Muted, focus);
    }

    internal void ShowPacing(Pacing? data)
    {
        pacingState.Text = "Aktuell";
        reportedFps.Text = data?.ReportedFps?.ToString("N1") ?? "—";
        presentedFps.Text = data?.PresentedFps?.ToString("N1") ?? "—";
        var delta = data?.PresentedFps - data?.ReportedFps;
        pacingDelta.Text = delta?.ToString("+0.0;−0.0;0.0") ?? "—";
        pacingDelta.ForeColor = delta is double diff && data?.ReportedFps is double reported
            && Math.Abs(diff) >= Math.Max(3, reported * .1)
            ? Coral : Muted;
        pacingOver50.Text = data?.Over50Percent?.ToString("0.0 '%'") ?? "—";
        pacingOver50.ForeColor = data?.Over50Percent > 0 ? Coral : Ink;

        pacingTrace.Display(data);
        var intervals = data?.IntervalsMs ?? [];
        pacingRhythm.Text = "—";
        pacingRhythm.ForeColor = Muted;
        if (intervals.Length < 6) return;
        // Allow ordinary refresh quantization (e.g. 16.7 / 25 ms at 120 Hz).
        double mean = intervals.Average();
        double deviation = Math.Sqrt(intervals.Average(ms => (ms - mean) * (ms - mean)));
        bool uneven = deviation > Math.Max(5, mean * .2);
        pacingRhythm.Text = uneven ? "Ungleichmäßig" : "Gleichmäßig";
        pacingRhythm.ForeColor = uneven ? Coral : Mint;
    }

    private sealed class IntervalTrace : Control
    {
        private double[] intervals = [];
        private string p95 = "—";

        public IntervalTrace()
        {
            Name = "PacingTrace";
            AccessibleRole = AccessibleRole.Chart;
            AccessibleName = "Bildabstände · SurfaceFlinger";
            BackColor = Card;
            Font = new Font("Segoe UI", 9.5f);
            DoubleBuffered = ResizeRedraw = true;
            TabStop = false;
            Display(null);
        }

        public void Display(Pacing? data)
        {
            intervals = data?.IntervalsMs ?? [];
            p95 = data?.P95Ms?.ToString("0.0 'ms'") ?? "—";
            Text = AccessibleDescription = intervals.Length == 0 ? "Keine Bildabstände" :
                $"{intervals.Length} Bildabstände · P95 {p95} · Linien bei 33 und 50 ms · neueste rechts";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            int X(int x) => (int)Math.Round(x * Width / 700d);
            int Y(double y) => (int)Math.Round(y * Height / 102d);
            int Level(double ms) => Y(94 - Math.Min(68, ms));
            void Label(string text, int x, int center, Color color, TextFormatFlags align) =>
                TextRenderer.DrawText(g, text, Font, new Rectangle(X(x), center - Y(11), X(687 - x), Y(22)),
                    color, align | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            Label(AccessibleName!, 14, Y(14), Ink, TextFormatFlags.Left);
            Label($"P95  {p95}     ·     0–68+ ms     ·     neu →", 300, Y(14), Muted, TextFormatFlags.Right);
            int left = X(62), right = X(687), bottom = Y(94);
            using var grid = new Pen(Color.FromArgb(78, 96, 114));
            foreach (int ms in new[] { 33, 50 })
            {
                int y = Level(ms);
                g.DrawLine(grid, left, y, right, y);
                Label($"{ms} ms", 12, y, Muted, TextFormatFlags.Left);
            }
            if (intervals.Length == 0)
            {
                Label(Text, 62, Y(80), Muted, TextFormatFlags.HorizontalCenter);
                return;
            }
            // Fixed scale: identical heights across updates, one bar per interval, never a smoothed mean.
            using var bar = new SolidBrush(Mint);
            double step = (right - left) / (double)intervals.Length;
            int width = Math.Clamp((int)step - 1, 1, X(12));
            for (int i = 0; i < intervals.Length; i++)
            {
                int x = left + (int)((i + .5) * step) - width / 2;
                int y = Level(intervals[i]);
                var color = intervals[i] > 50 ? Coral : Mint;
                bar.Color = Color.FromArgb(90, color);
                g.FillRectangle(bar, x, y, width, bottom - y);
                bar.Color = color;
                g.FillRectangle(bar, x, y, width, Y(3));
            }
        }
    }
}