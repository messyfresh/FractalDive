using System.Globalization;
using Avalonia;
using FractalDive.App.Updates;
using FractalDive.Core;
using Velopack;

namespace FractalDive.App;

sealed class Program
{
    public static string[] StartupArgs { get; private set; } = [];

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        StartupArgs = args;

        if (args.Length >= 2 && args[0] == "--version") { File.WriteAllText(args[1], AppVersion.Current); return 0; }

        // Headless state hooks (used by build verification / the kill test —
        // they drive the real product store, never a test double):
        //   --seed-scene X Y SPAN [PALETTE] [FAMILY]  write a scene as current + a history entry
        //   --dump-state PATH                 write "X|Y|SPAN|PALETTE|FAMILY" of the current scene
        //   --inspect-db PATH OUTFILE         dump current/history/spots of an arbitrary state DB
        //   --open-lab                        open with the Equation Lab visible (handled by MainViewModel)
        if (args.Length >= 4 && args[0] == "--seed-scene")
        {
            using var store = StatePaths.OpenDefault();
            var scene = new SceneSnapshot(
                args[1], args[2], args[3],
                CameraMath.ZoomForSpanString(args[3]),
                args.Length >= 6 ? args[5] : "mandelbrot",
                args.Length >= 5 ? args[4] : "rainbow", "auto", 1);
            store.SaveScene(scene);
            store.CommitHistoryEntry(scene, "seed", null);
            Console.WriteLine("SEEDED " + scene.CenterX + "|" + scene.CenterY + "|" + scene.HorizontalSpan
                + "|" + scene.PaletteId + "|" + scene.FractalId);
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--backup-now")
        {
            // Debug/verification hook: run the exit backup against the real store.
            // Result goes to a file: this is a WinExe, console output is unreliable.
            var resultPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FractalDive", "backup-now-result.txt");
            try
            {
                using var store = StatePaths.OpenDefault();
                store.BackupTo(StatePaths.BackupDbPath);
                File.WriteAllText(resultPath,
                    "BACKUP-OK path=" + StatePaths.BackupDbPath +
                    " exists=" + File.Exists(StatePaths.BackupDbPath));
            }
            catch (Exception ex)
            {
                File.WriteAllText(resultPath, "BACKUP-FAILED " + ex);
            }
            return 0;
        }

        if (args.Length >= 2 && args[0] == "--dump-state")
        {
            using var store = StatePaths.OpenDefault();
            var scene = store.LoadCurrent();
            File.WriteAllText(args[1], scene is null
                ? "EMPTY"
                : string.Join("|", scene.CenterX, scene.CenterY, scene.HorizontalSpan, scene.PaletteId, scene.FractalId));
            return 0;
        }

        // Round 4 migration check: a Round 3 state DB must open under the
        // new code with history/spots intact.
        if (args.Length >= 3 && args[0] == "--inspect-db")
        {
            var lines = new List<string>();
            try
            {
                using var store = new SceneStore(args[1]);
                var cur = store.LoadCurrent();
                lines.Add("current=" + (cur is null ? "EMPTY"
                    : string.Join("|", cur.CenterX, cur.CenterY, cur.HorizontalSpan, cur.PaletteId, cur.FractalId)));
                lines.Add("history=" + store.HistoryCount);
                var spots = store.ListSpots();
                lines.Add("spots=" + spots.Count);
                foreach (var s in spots)
                    lines.Add("spot=" + s.Name + "|" + string.Join("|",
                        s.Scene.CenterX, s.Scene.CenterY, s.Scene.HorizontalSpan, s.Scene.PaletteId, s.Scene.FractalId));
                foreach (var e in store.GetHistory())
                    lines.Add("entry=" + e.Id + "|" + e.Kind + "|" + string.Join("|",
                        e.Scene.CenterX, e.Scene.CenterY, e.Scene.HorizontalSpan, e.Scene.PaletteId, e.Scene.FractalId));
            }
            catch (Exception ex) { lines.Add("ERROR " + ex.Message); }
            File.WriteAllLines(args[2], lines);
            return 0;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
