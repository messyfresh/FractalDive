using System.Diagnostics;
using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 2 Task B recovery-spike tests. Gate criteria:
/// (1) a 10^100-class location round-trips EXACTLY (string equality);
/// (2) a process killed mid-transaction leaves the last committed scene intact;
/// (3) preferences live outside the scene/history chain.
/// </summary>
public class SceneStoreTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "fractaldivetests", Guid.NewGuid().ToString("N"));

    public SceneStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string DbPath(string name) => Path.Combine(_dir, name);

    [Fact]
    public void DeepLocation_RoundTrips_Exactly()
    {
        var scene = CrashTestScenes.A;
        // Sanity: the fixture really is a 10^100-class location.
        Assert.Equal(120, scene.CenterX.Split('.')[1].Length);
        Assert.StartsWith("0." + new string('0', 99), scene.HorizontalSpan);

        using var store = new SceneStore(DbPath("roundtrip.db"));
        Assert.Equal("wal", store.JournalMode);
        store.SaveScene(scene);

        var loaded = store.LoadCurrent();
        Assert.NotNull(loaded);
        Assert.Equal(scene.CenterX, loaded!.CenterX);
        Assert.Equal(scene.CenterY, loaded.CenterY);
        Assert.Equal(scene.HorizontalSpan, loaded.HorizontalSpan);
        Assert.Equal(scene.Zoom, loaded.Zoom);
        Assert.Equal(scene.FractalId, loaded.FractalId);
        Assert.Equal(scene.PaletteId, loaded.PaletteId);
        Assert.Equal(scene.IterationPolicy, loaded.IterationPolicy);
        Assert.Equal(scene.SceneVersion, loaded.SceneVersion);
    }

    [Fact]
    public void Reopen_Preserves_Committed_Scene()
    {
        var db = DbPath("reopen.db");
        using (var store = new SceneStore(db))
            store.SaveScene(CrashTestScenes.A);
        using var reopened = new SceneStore(db);
        Assert.Equal(CrashTestScenes.A, reopened.LoadCurrent());
    }

    [Fact]
    public async Task Killed_MidTransaction_LastCommittedSceneSurvives()
    {
        var db = DbPath("crash.db");
        var marker = Path.Combine(_dir, "marker");
        var writerDll = FindCrashWriterDll();

        var psi = new ProcessStartInfo("dotnet", $"exec \"{writerDll}\" \"{db}\" \"{marker}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var proc = Process.Start(psi)!;
        var stderr = new System.Text.StringBuilder();
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
        proc.BeginErrorReadLine();

        // Wait until the writer signals its B transaction is open, then kill it.
        // (Never read the child's streams synchronously here: a redirected
        // stream stays open for the child's whole lifetime and would block.)
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!File.Exists(marker + ".b"))
        {
            Assert.False(proc.HasExited,
                "CrashWriter exited before opening its B transaction: " + stderr);
            Assert.True(DateTime.UtcNow < deadline,
                "CrashWriter never opened its B transaction: " + stderr);
            await Task.Delay(100);
        }
        proc.Kill(entireProcessTree: true);
        await proc.WaitForExitAsync();

        // The store must return A — B was never committed.
        using var store = new SceneStore(db);
        var loaded = store.LoadCurrent();
        Assert.Equal(CrashTestScenes.A, loaded);
    }

    [Fact]
    public void Preferences_Live_Outside_SceneHistory()
    {
        using var store = new SceneStore(DbPath("prefs.db"));
        store.SetPreference("wheel_factor_per_notch", "2.0");
        var before = store.SnapshotCount;

        store.SaveScene(CrashTestScenes.A);
        store.SaveScene(CrashTestScenes.B);

        // Saving scenes never touches preferences, and preferences never
        // create scene/history entries.
        Assert.Equal("2.0", store.GetPreference("wheel_factor_per_notch"));
        Assert.Equal(before + 2, store.SnapshotCount);
        store.SetPreference("wheel_factor_per_notch", "1.2");
        Assert.Equal(before + 2, store.SnapshotCount);
        Assert.Equal("1.2", store.GetPreference("wheel_factor_per_notch"));
        Assert.Equal(CrashTestScenes.B, store.LoadCurrent());
    }

    private static string FindCrashWriterDll()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FractalDive.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var dll = Path.Combine(dir!.FullName, "tools", "SceneStoreCrashWriter", "bin",
            "Debug", "net10.0-windows10.0.19041.0", "SceneStoreCrashWriter.dll");
        Assert.True(File.Exists(dll),
            $"CrashWriter not built at {dll}. Build the full solution first (dotnet build FractalDive.sln).");
        return dll;
    }
}
