using System.Globalization;
using Avalonia;
using FractalDive.Core;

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
        StartupArgs = args;

        // Headless state hooks (used by build verification / the kill test —
        // they drive the real product store, never a test double):
        //   --seed-scene X Y SPAN [PALETTE]   write a scene as current + a history entry
        //   --dump-state PATH                 write "X|Y|SPAN|PALETTE" of the current scene
        if (args.Length >= 4 && args[0] == "--seed-scene")
        {
            using var store = StatePaths.OpenDefault();
            decimal span = CameraMath.ParseDec(args[3]);
            var scene = new SceneSnapshot(
                args[1], args[2], args[3],
                CameraMath.ZoomForSpan(span),
                "mandelbrot", args.Length >= 5 ? args[4] : "rainbow", "auto", 1);
            store.SaveScene(scene);
            store.CommitHistoryEntry(scene, "seed", null);
            Console.WriteLine("SEEDED " + scene.CenterX + "|" + scene.CenterY + "|" + scene.HorizontalSpan);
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
                : string.Join("|", scene.CenterX, scene.CenterY, scene.HorizontalSpan, scene.PaletteId));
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
