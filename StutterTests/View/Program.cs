using OdinBench;

int passed = 0;
void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
    Console.WriteLine("PASS " + description);
    passed++;
}

// Check the public entry point without constructing a window or running a message loop.
var form = typeof(StutterReport).Assembly.GetType("OdinBench.StutterView");
Check(form is { IsNotPublic: true, IsSealed: true } && form.BaseType == typeof(Form) &&
      form.GetConstructor([typeof(string), typeof(string), typeof(Func<string, StutterReport>)]) != null,
      "StutterView exposes the integration constructor");

string root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"fixture-{Guid.NewGuid():N}")).FullName;
string Run(string name)
{
    string path = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
    File.WriteAllText(Path.Combine(path, "samples.jsonl"), "{}");
    return path;
}
try
{
    string newest = Run("20260101-110000-a");
    string old = Run("20260101-100000-b");
    Directory.CreateDirectory(Path.Combine(root, "zzz"));
    var data = new StutterReport("Spiel", 120, 12, 4, 1, "Lücke", "Aktiv", []);
    int caller = Environment.CurrentManagedThreadId, worker = -1;
    string? analyzed = null;
    var page = await StutterPage.LoadAsync(root, null, path =>
    {
        worker = Environment.CurrentManagedThreadId;
        analyzed = path;
        return data;
    });
    Check(page.Folders.SequenceEqual([newest, old]) && page.Index == 0 && analyzed == newest && page.Report == data,
          "newest RunLog timestamp wins, unrelated folders excluded");
    Check(worker != caller, "analyzer runs off caller thread");
    page = await StutterPage.LoadAsync(root, old + Path.DirectorySeparatorChar, path => data with { Game = path });
    Check(page.Index == 1 && page.Report?.Game == old, "current recording takes precedence");
    string added = Run("20260101-120000-c");
    page = await StutterPage.LoadAsync(root, old, path => data with { Game = path, Intervals = 121 });
    Check(page.Folders[0] == added && page.Index == 2 && page.Report is { Intervals: 121 } && page.Report.Game == old,
          "refresh rescans and reanalyzes selected older recording");
    page = await StutterPage.LoadAsync(root, Path.Combine(root, "gone"), path => data with { Game = path });
    Check(page.Report?.Game == added, "missing selection falls back to newest");
    page = await StutterPage.LoadAsync(root, old, _ => throw new IOException("Lesefehler"));
    Check(page.Index == 2 && page.Folders.Length == 3 && page.Report == null && page.Message.Contains("Lesefehler"),
          "analysis error leaves other runs selectable, no stale report");
    string missing = Path.Combine(root, "missing");
    page = await StutterPage.LoadAsync(missing, null, _ => data);
    Check(page.Index == -1 && page.Folders.Length == 0 && page.Report == null && page.Message.Length > 0 && !Directory.Exists(missing),
          "missing root handled without creating directories");
    string empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
    page = await StutterPage.LoadAsync(empty, old, _ => data);
    Check(page.Index == -1 && page.Report == null && page.Message.Contains("Keine"), "no recordings in this root");
    page = await StutterPage.LoadAsync(root, null, _ => data);
    Check(new[] { "Spiel", "120 Intervalle", "> 50 ms: 12", "> 100 ms: 4", "> 200 ms: 1", "Lücke", "Aktiv" }.All(page.Message.Contains),
          "report shows game, interval counts, coverage and deep status");
    page = await StutterPage.LoadAsync(root, null, _ => new StutterReport("", 0, 0, 0, 0, "GameNative", "", []));
    Check(page.Message.Contains("GameNative") && page.Message.Contains("Keine") && page.Message.Contains("Tiefenanalyse: nicht verfügbar") && !page.Message.Contains("ms: 0"),
          "missing frames and deep counters are not presented as measured zero");
    var points = Enumerable.Range(1, 25).Select(n =>
        new StutterEvent(n * 1000 + 123, n * 10, $"Hinweis-{n}", $"Beleg-{n}", $"vorher\nnachher-{n}")).ToArray();
    page = await StutterPage.LoadAsync(root, null, _ => data with { Events = points });
    Check(page.Rows.Length == 20 && page.Rows[0].Contains($"{25.123:0.000} s") && page.Rows[0].Contains($"{250:0.00} ms")
          && page.Rows[19].Contains($"{60:0.00} ms"), "20 longest durations, descending, with relative timestamps");
    string selected = page.Details(1);
    Check(selected.Contains("Hinweis-24") && selected.Contains("Beleg-24") && selected.Contains("vorher\r\nnachher-24")
          && !selected.Contains("Beleg-25"), "selection follows ranking, multiline evidence and timeline preserved");
    Check(!page.Details(-1).Contains("Hinweis-24") && !page.Details(20).Contains("Beleg-5"),
          "cleared selection cannot show another event");
    page = await StutterPage.LoadAsync(root, null, _ => data with { Events = [new(0, 60, "", "", "")] });
    Check(page.Details(0).Contains("nicht verfügbar"), "missing detail fields marked unavailable");
}
finally
{
    Directory.Delete(root, true);
}
var screen = new Rectangle(1920, 0, 1920, 1010);
var proposed = new Rectangle(1980, -50, 1800, 1100);
Check(screen.Contains(StutterView.Fit(proposed, screen)), "window stays in working area on scaled secondary display");
Check(StutterView.Fit(new Rectangle(2000, 40, 1560, 900), screen) == new Rectangle(2000, 40, 1560, 900),
      "150% 1080p bounds retained when available");
// Structural smoke test only: never launch a WinForms window in this project.
var types = form!.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
    .Select(f => f.FieldType).ToArray();
Check(types.Contains(typeof(ComboBox)) && types.Contains(typeof(Button)) && types.Contains(typeof(ListBox))
      && types.Count(t => t == typeof(TextBox)) >= 2, "run selection, refresh, event list, summary and detail panes");
Console.WriteLine($"{passed} checks passed");
