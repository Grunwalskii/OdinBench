namespace OdinBench;

internal sealed partial class MainForm
{
    private sealed class Readout : TextBox
    {
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Inset();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (IsHandleCreated) Inset();
        }

        private void Inset()
        {
            // Native multiline EDIT ignores Control.Padding. Use equal left/right
            // text margins, including wrapped lines, without altering copied text.
            const int EM_SETMARGINS = 0xD3, Both = 3;
            int margin = Math.Max(6, Font.Height / 2);
            var message = Message.Create(Handle, EM_SETMARGINS, Both, margin | (margin << 16));
            DefWndProc(ref message);
        }
    }

    private sealed record Design(Control Control, Rectangle Bounds, float Points);
    private Design[] layout = [];
    private bool fitting;

    private void InitializeLayout()
    {
        layout = Controls.Cast<Control>().Select(c => new Design(c, c.Bounds, c.Font.SizeInPoints)).ToArray();
        ClientSizeChanged += (_, _) => FitDashboard();
        DpiChanged += (_, _) => BeginInvoke(FitDashboard);
    }

    // Always use the original 96-DPI grid. Scaling the previous bounds accumulates
    // rounding errors when moving between displays. Keep a legible scroll floor.
    private void FitDashboard()
    {
        if (fitting || WindowState == FormWindowState.Minimized || Disposing || IsDisposed) return;
        fitting = true;
        SuspendLayout();
        try
        {
            AutoScrollPosition = Point.Empty;
            int width = ClientSize.Width + (VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0);
            int height = ClientSize.Height + (HorizontalScroll.Visible ? SystemInformation.HorizontalScrollBarHeight : 0);
            double sx = Math.Max(.84, width / 1880d), sy = Math.Max(.84, height / 965d);
            int X(int x) => (int)Math.Round(x * sx);
            int Y(int y) => (int)Math.Round(y * sy);
            AutoScrollMinSize = new Size(X(1880), Y(965));
            foreach (var (c, b, points) in layout)
            {
                float pixels = (float)Math.Round(points * 96 / 72 * Math.Min(sx, sy), 1);
                var old = c.Font;
                if (old.Unit != GraphicsUnit.Pixel || old.Size != pixels)
                {
                    c.Font = new Font(old.FontFamily, pixels, old.Style, GraphicsUnit.Pixel);
                    old.Dispose();
                }
                c.Bounds = Rectangle.FromLTRB(X(b.Left), Y(b.Top), X(b.Right), Y(b.Bottom));
            }
        }
        finally { ResumeLayout(); fitting = false; }
    }
}
