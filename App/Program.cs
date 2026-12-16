using System.Runtime.CompilerServices;
[assembly: InternalsVisibleTo("AppTests")]

namespace OdinBench;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OdinBench", "Runs");
        using var form = new MainForm(root, CaptureSession.RunAsync, ContainerReader.Device(), ContainerReader.ReadScalingAsync);
        var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName.Equals(@"\\.\DISPLAY1", StringComparison.OrdinalIgnoreCase))
            ?? Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position);
        // Create the normal HWND on the chosen monitor first, then let Windows
        // maximize it within the work area. Never force placement on later moves.
        var area = screen.WorkingArea;
        form.Bounds = Rectangle.Inflate(area, -area.Width / 18, -area.Height / 18);
        form.Load += (_, _) => form.WindowState = FormWindowState.Maximized;
        Application.Run(form);
    }
}