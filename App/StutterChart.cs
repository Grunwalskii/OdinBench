namespace OdinBench;

internal sealed partial class MainForm
{
    // One surface for the whole comparison. Rebuild text and scales only on selection or refresh.
    internal sealed class StutterChart : Control
    {
        private static readonly string[] Phases = ["Davor", "Im Messfenster", "Danach"];
        private static readonly Color FocusColumn = Color.FromArgb(26, 56, 61);
        private static readonly Color Blue = Color.FromArgb(136, 185, 241);
        private sealed record Cell(string Text, double? Fraction);
        private sealed record Row(string Title, bool Signed, Cell[] Cells);
        private readonly List<Row> rows = [];
        private string[] spans = [];

        public StutterChart()
        {
            Name = "Chart";
            AccessibleName = "Messwerte rund um das ausgewählte Bild";
            AccessibleRole = AccessibleRole.Chart;
            BackColor = Card;
            Font = new Font("Segoe UI", 10.5f);
            DoubleBuffered = ResizeRedraw = true;
            TabStop = false;
        }

        private static string Value(double? number, string unit, bool signed = false)
        {
            if (number is not double n) return "—";
            string sign = n < 0 ? "−" : signed && n > 0 ? "+" : "";
            double magnitude = Math.Abs(n);
            string value = magnitude is > 0 and < .01 ? "<0,01" : magnitude.ToString(magnitude < 1 ? "0.##" : "0.#");
            return $"{sign}{value} {unit}";
        }

        internal void Display(StutterEvent? item)
        {
            rows.Clear();
            if (item == null)
            {
                Text = AccessibleDescription = "Für den Vergleich fehlen einzelne Bildzeiten.";
                Invalidate();
                return;
            }
            FrameWindow?[] windows = [item.Before, item.During, item.After];
            spans = windows.Select(w => Value(w?.SpanMs, "ms")).ToArray();
            void Add(string name, string unit, Func<FrameWindow, double?> select, bool signed = false)
            {
                var values = windows.Select(w => w == null ? null : select(w)).ToArray();
                double max = unit == "%" ? 100 : values.Max(v => Math.Abs(v ?? 0));
                rows.Add(new(name, signed, values.Select(v => new Cell(Value(v, unit, signed), max > 0 ? v / max : v)).ToArray()));
            }
            if (windows.Any(w => w?.GameReadMiB != null)) Add("Spiel liest", "MiB", w => w.GameReadMiB);
            else Add("System liest", "MiB", w => w.SystemReadMiB);
            Add("GPU-Speicher ±", "MiB", w => w.GpuDeltaMiB, signed: true);
            Add("RAM-Wartezeit · System", "ms", w => w.MemoryWaitMs);
            Add("I/O-Wartezeit · System", "ms", w => w.IoWaitMs);
            Add("CPU-Last", "%", w => w.CpuPercent);
            Add("GPU-Last", "%", w => w.GpuPercent);
            Add("Thread-Wartezeit max.", "ms", w => w.ThreadWaitMs);
            Text = AccessibleDescription = string.Join("\r\n", new[] { string.Join(" | ", Phases), "Dauer: " + string.Join(" | ", spans) }
                .Concat(rows.Select(row => row.Title + ": " + string.Join(" | ", row.Cells.Select(c => c.Text)))));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            using var bold = new Font(Font, FontStyle.Bold);
            using var brush = new SolidBrush(Card);
            int X(int x) => (int)Math.Round(x * Width / 664d);
            int Y(int y) => (int)Math.Round(y * Height / 438d);
            void Block(Color color, int x, int y, int width, int height)
            {
                brush.Color = color;
                g.FillRectangle(brush, X(x), Y(y), X(x + width) - X(x), Y(y + height) - Y(y));
            }
            void Draw(string value, Color color, int x, int y, int width, bool strong = false, bool left = false)
            {
                var bounds = new Rectangle(X(x), Y(y), X(width), Y(24));
                TextRenderer.DrawText(g, value, strong ? bold : Font, bounds, color,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                    TextFormatFlags.EndEllipsis | (left ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter));
            }
            if (rows.Count == 0)
            {
                Draw(Text, Muted, 0, 204, 664);
                return;
            }
            const int start = 202, column = 154;
            Block(FocusColumn, start + column, 0, column, 438);
            Block(Mint, start + column, 0, column, 3);
            Draw("Vergleich", Ink, 12, 7, 188, true, true);
            Draw("Fensterdauer", Muted, 12, 30, 188, left: true);
            for (int i = 0; i < 3; i++)
            {
                int x = start + i * column;
                Draw(Phases[i], i == 1 ? Mint : Ink, x, 7, column, true);
                Draw(spans[i], Muted, x, 30, column);
            }
            for (int j = 0; j < rows.Count; j++)
            {
                var row = rows[j];
                int y = 60 + j * 54;
                Block(Color.FromArgb(56, 73, 89), 12, y, 640, 1);
                Draw(row.Title, Ink, 12, y + 15, 190, left: true);
                for (int i = 0; i < 3; i++)
                {
                    var cell = row.Cells[i];
                    int x = start + i * column;
                    Draw(cell.Text, cell.Fraction == null ? Muted : Ink, x, y + 5, column, i == 1);
                    if (cell.Fraction is not double fraction) continue;
                    int origin = x + (row.Signed ? 77 : 15);
                    int length = (int)Math.Round(Math.Clamp(fraction, -1, 1) * (row.Signed ? 62 : 124));
                    Block(Color.FromArgb(60, 79, 98), x + 15, y + 34, 124, 6);
                    Block(fraction < 0 ? Coral : i == 1 ? Mint : Blue, origin + Math.Min(0, length), y + 34, Math.Abs(length), 6);
                    if (row.Signed) Block(Muted, origin, y + 31, 1, 12);
                }
            }
        }
    }
}
