using System.Diagnostics;
using System.Security.Cryptography;
using FractalDive.Core;
using FractalDive.Core.Lab;
using Xunit.Abstractions;

namespace FractalDive.Tests;

/// <summary>
/// Round 6 coordinator tests: Lab session behaviour (apply model, draft,
/// zoom cap), store isolation (the Lab can never touch main state — proven
/// at API level, at file-byte level, and under a killed-mid-transaction
/// crash), and GPU identity agreement between Lab-compiled equations and
/// the built-in families they duplicate.
/// </summary>
[Collection("GpuTests")]
public class LabSessionTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "fractaldivetests", Guid.NewGuid().ToString("N"));

    public LabSessionTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string LabDb(string name) => Path.Combine(_dir, name);

    [Fact]
    public void FreshLab_StartsAtDefaultEquationAndFraming()
    {
        using var lab = new LabSession(LabDb("lab.db"));
        Assert.Equal("z^2 + c", lab.EquationText);
        Assert.Equal(LabSession.DefaultCenterX, lab.Camera.CenterXString);
        Assert.Equal(LabSession.DefaultCenterY, lab.Camera.CenterYString);
        Assert.Equal(LabSession.DefaultSpan, lab.Camera.SpanString);
        Assert.Equal(1, lab.HistoryCount);
        Assert.All(lab.GetHistory(), e => Assert.Equal("lab", e.Scene.FractalId));
    }

    [Fact]
    public void ApplySuccess_SwitchesEquation_ResetsFraming_StartsFreshHistory()
    {
        using var lab = new LabSession(LabDb("lab.db"));
        // Move somewhere first so the reset is observable.
        lab.Camera.CopyFrom(FractalCamera.FromStrings("-0.75", "0.1", "0.5"));
        lab.CommitGesture("zoom");
        Assert.Equal(2, lab.HistoryCount);

        var result = lab.TryApply("z^3+c");
        Assert.True(result.Success, result.Error);
        Assert.Equal("z^3 + c", lab.EquationText);
        Assert.Equal(LabSession.DefaultCenterX, lab.Camera.CenterXString);
        Assert.Equal(LabSession.DefaultSpan, lab.Camera.SpanString);
        Assert.Equal(1, lab.HistoryCount); // fresh history for the new equation
    }

    [Fact]
    public void ApplyFailure_KeepsLastGoodEquationCameraAndHistory()
    {
        using var lab = new LabSession(LabDb("lab.db"));
        Assert.True(lab.TryApply("z^3-z+c").Success);
        lab.Camera.CopyFrom(FractalCamera.FromStrings("-0.16", "0.65", "0.05"));
        lab.CommitGesture("zoom");
        var sceneBefore = lab.CurrentScene();
        int historyBefore = lab.HistoryCount;
        string equationBefore = lab.EquationText;

        foreach (string broken in new[] { "z^^2", "sin(z)+c", "z^2+", "", "z/(2-2)" })
        {
            var result = lab.TryApply(broken);
            Assert.False(result.Success, broken);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
            Assert.Equal(equationBefore, lab.EquationText);
            Assert.Equal(sceneBefore, lab.CurrentScene());
            Assert.Equal(historyBefore, lab.HistoryCount);
            Assert.Equal(broken, lab.DraftText); // the draft is remembered
        }
    }

    [Fact]
    public void DraftAndLastGood_SurviveReopen()
    {
        var db = LabDb("lab.db");
        using (var lab = new LabSession(db))
        {
            Assert.True(lab.TryApply("z^4+c").Success);
            lab.DraftText = "z^5+c (not applied)";
        }
        using var reopened = new LabSession(db);
        Assert.Equal("z^4 + c", reopened.EquationText);
        Assert.Equal("z^5+c (not applied)", reopened.DraftText);
    }

    [Fact]
    public void ZoomCap_SpanBoundsAreEnforced()
    {
        Assert.True(LabSession.SpanAllowed("0.000001"));   // exactly at the cap
        Assert.True(LabSession.SpanAllowed("3.5"));
        Assert.True(LabSession.SpanAllowed("100"));
        Assert.False(LabSession.SpanAllowed("0.0000009")); // below the cap
        Assert.False(LabSession.SpanAllowed("0.000000001"));
        Assert.False(LabSession.SpanAllowed("100.1"));

        var tiny = FractalCamera.FromStrings("0", "0", "1e-9").Span;
        var clamped = LabSession.ClampSpan(tiny);
        Assert.Equal(0, clamped.CompareTo(BigFloat.Parse(LabSession.MinSpan, tiny.Precision)));
        var huge = FractalCamera.FromStrings("0", "0", "500").Span;
        Assert.Equal(0, LabSession.ClampSpan(huge).CompareTo(BigFloat.Parse(LabSession.MaxSpan, huge.Precision)));
        var inside = FractalCamera.FromStrings("0", "0", "0.25").Span;
        Assert.Equal(0, LabSession.ClampSpan(inside).CompareTo(inside));
    }

    [Fact]
    public void Examples_AllParseAndCompile()
    {
        Assert.Equal(
            new[] { "z^2+c", "z^3+c", "z^3-z+c", "z^4+c", "z^2+z+c" },
            LabSession.Examples);
        foreach (string example in LabSession.Examples)
        {
            var parsed = EquationParser.Parse(example);
            Assert.True(parsed.Success, example + ": " + parsed.Error);
            Assert.True(LabCompiler.TryCompile(parsed.Root!, parsed.CanonicalText!,
                out var program, out var error), example + ": " + error);
            Assert.NotNull(program);
        }
    }

    [Fact]
    public void LabPreferences_StayOutOfMainStore()
    {
        var labDb = LabDb("lab.db");
        var mainDb = LabDb("main.db");
        using (var lab = new LabSession(labDb))
            lab.SetPreference("wheel_factor_per_notch", "3.25");
        using var main = new SceneStore(mainDb);
        Assert.Null(main.GetPreference("wheel_factor_per_notch"));
        using var labStore = new SceneStore(labDb);
        Assert.Equal("3.25", labStore.GetPreference("wheel_factor_per_notch"));
    }
}

/// <summary>Isolation: a full Lab session — and a Lab crash — leave the main
/// store's content identical, at API level and at raw file-byte level.</summary>
[Collection("GpuTests")]
public class LabIsolationTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "fractaldivetests", Guid.NewGuid().ToString("N"));

    public LabIsolationTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string Db(string name) => Path.Combine(_dir, name);

    private static SceneSnapshot MainScene(string x, string y, string span, string palette = "rainbow") =>
        new(x, y, span, CameraMath.ZoomForSpan(CameraMath.ParseDec(span)),
            "mandelbrot", palette, "auto", 1);

    private static string DumpStore(SceneStore store)
    {
        var sb = new System.Text.StringBuilder();
        var current = store.LoadCurrent();
        sb.Append("current=").Append(current?.ToString() ?? "null").AppendLine();
        sb.Append("snapshots=").Append(store.SnapshotCount)
          .Append(" history=").Append(store.HistoryCount)
          .Append(" head=").Append(store.CurrentHistoryEntryId).AppendLine();
        foreach (var e in store.GetHistory())
            sb.Append("hist ").Append(e.Id).Append(' ').Append(e.Kind).Append(' ')
              .Append(e.Scene).Append(" thumb=")
              .Append(e.ThumbnailPng is null ? "-" : Convert.ToBase64String(e.ThumbnailPng)).AppendLine();
        foreach (var s in store.ListSpots())
            sb.Append("spot ").Append(s.Id).Append(' ').Append(s.Name).Append(' ')
              .Append(s.Scene).Append(" thumb=")
              .Append(s.ThumbnailPng is null ? "-" : Convert.ToBase64String(s.ThumbnailPng)).AppendLine();
        foreach (string key in new[] { "wheel_factor_per_notch", "lab_equation", "lab_draft" })
            sb.Append("pref ").Append(key).Append('=')
              .Append(store.GetPreference(key) ?? "null").AppendLine();
        return sb.ToString();
    }

    private static string HashFile(string path)
    {
        if (!File.Exists(path)) return "missing";
        // Permissive sharing: SqliteConnection pooling can keep a disposed
        // store's file open; the bytes are what matter, not the handle.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private string SeedMainStore(string mainDb)
    {
        string dump;
        using (var main = new SceneStore(mainDb))
        {
            main.CommitHistoryEntry(MainScene("-0.5", "0", "3.5"), "home", null);
            main.CommitHistoryEntry(
                MainScene("-0.743643887037151", "0.131825904205330", "0.000000003"), "zoom", null);
            main.SaveSpot("Seahorse", MainScene("-0.16", "0.65", "0.05", "ocean"), [9, 8, 7]);
            main.SetPreference("wheel_factor_per_notch", "2.0");
            dump = DumpStore(main);
        }
        return dump;
    }

    [Fact]
    public void FullLabSession_LeavesMainStoreByteAndRowStable()
    {
        var mainDb = Db("main.db");
        var labDb = Db("lab.db");
        string dumpBefore = SeedMainStore(mainDb);
        string hashBefore = HashFile(mainDb);
        string walBefore = HashFile(mainDb + "-wal");

        // A full Lab session: applies, a failure, gestures, undo, palette,
        // draft edits, Lab-local preferences.
        using (var lab = new LabSession(labDb))
        {
            Assert.True(lab.TryApply("z^3-z+c").Success);
            lab.Camera.CopyFrom(FractalCamera.FromStrings("-0.2", "0.3", "0.01"));
            lab.CommitGesture("zoom");
            Assert.False(lab.TryApply("z^^9").Success);
            lab.PaletteId = "ocean";
            lab.Undo();
            lab.Redo();
            lab.DraftText = "fold(z)^2+c";
            lab.SetPreference("wheel_factor_per_notch", "9.9");
            Assert.True(lab.TryApply("fold(z)^2+c").Success);
            Assert.All(lab.GetHistory(), e => Assert.Equal("lab", e.Scene.FractalId));
        }

        Assert.Equal(hashBefore, HashFile(mainDb));
        Assert.Equal(walBefore, HashFile(mainDb + "-wal"));
        using var mainAfter = new SceneStore(mainDb);
        Assert.Equal(dumpBefore, DumpStore(mainAfter));
        Assert.All(mainAfter.GetHistory(), e => Assert.NotEqual("lab", e.Scene.FractalId));
        Assert.All(mainAfter.ListSpots(), s => Assert.NotEqual("lab", s.Scene.FractalId));
        // The main session scene is exactly where it was left.
        Assert.Equal(
            MainScene("-0.743643887037151", "0.131825904205330", "0.000000003"),
            mainAfter.LoadCurrent());
    }

    [Fact]
    public async Task LabCrashKilledMidTransaction_MainDbUntouched_LabKeepsCommittedScene()
    {
        var mainDb = Db("main.db");
        var labDb = Db("lab.db");
        SeedMainStore(mainDb);
        string hashBefore = HashFile(mainDb);

        var marker = Path.Combine(_dir, "marker");
        var writerDll = FindCrashWriterDll();
        var psi = new ProcessStartInfo("dotnet", $"exec \"{writerDll}\" \"{labDb}\" \"{marker}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var proc = Process.Start(psi)!;
        var stderr = new System.Text.StringBuilder();
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
        proc.BeginErrorReadLine();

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

        // The Lab store returns its last committed scene (A), never B.
        using var labStore = new SceneStore(labDb);
        Assert.Equal(CrashTestScenes.A, labStore.LoadCurrent());
        // And the main database file was not touched by any of it.
        Assert.Equal(hashBefore, HashFile(mainDb));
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

/// <summary>GPU agreement: Lab-compiled identity equations must render the
/// same escape counts as the built-in families at the same view. Tolerance
/// is the documented graze tolerance: counts equal or within 1; anything
/// beyond that is a mismatch, and mismatches must be vanishingly rare.</summary>
[Collection("GpuTests")]
public class LabIdentityTests(ITestOutputHelper output)
{
    private const int W = 320, H = 200, Cap = 256;

    private static LabProgram Compile(string text)
    {
        var parsed = EquationParser.Parse(text);
        Assert.True(parsed.Success, parsed.Error);
        Assert.True(LabCompiler.TryCompile(parsed.Root!, parsed.CanonicalText!,
            out var program, out var error), error);
        return program!;
    }

    private async Task Agreement(string equation, string familyId)
    {
        var lab = await new LabRenderer().RenderAsync(new LabRenderRequest(
            Compile(equation), "-0.5", "0", "3.5", W, H, Cap));
        Assert.Equal("lab-fp64", lab.Stats.Tier);
        var builtin = await new ComputeSharpRenderer().RenderAsync(new RenderRequest(
            "-0.5", "0", "3.5", W, H, Cap, RenderQuality.Final, familyId));

        int total = W * H, exact = 0, mismatches = 0, worst = 0;
        bool flipY = Fractals.Get(familyId).FlipY;
        for (int j = 0; j < total; j++)
        {
            int x = j % W, y = j / W;
            // Round 12: the built-in Burning Ship is vertically flipped while
            // the Lab never flips, so compare it against the vertical mirror.
            int builtinIndex = flipY ? (H - 1 - y) * W + x : j;
            int diff = Math.Abs(lab.Counts[j] - builtin.Counts[builtinIndex]);
            if (diff == 0) exact++;
            else if (diff > 1) mismatches++;
            worst = Math.Max(worst, diff);
        }
        string report = $"{equation} vs {familyId}: {exact}/{total} exact " +
            $"({(double)exact / total:P2}), {mismatches} beyond graze tolerance, worst diff {worst}";
        output.WriteLine(report);
        // Round 12: comparing the flipped built-in Burning Ship against the
        // Lab's unflipped vertical mirror pairs a negated-span pixel row with
        // the H-1-y row; those two expressions for cy differ by up to 1 ULP,
        // which the chaotic BS boundary amplifies (~0.4% >±1 samples here).
        // Other identities keep the stricter 0.1% graze budget.
        int tolerance = flipY ? total / 200 : total / 1000;
        Assert.True(mismatches <= tolerance, report);
    }

    [Fact] public async Task MandelbrotIdentity() => await Agreement("z^2+c", Fractals.MandelbrotId);
    [Fact] public async Task Multibrot3Identity() => await Agreement("z^3+c", Fractals.Multibrot3Id);
    [Fact] public async Task Multibrot4Identity() => await Agreement("z^4+c", Fractals.Multibrot4Id);
    [Fact] public async Task TricornIdentity() => await Agreement("conj(z)^2+c", Fractals.TricornId);
    [Fact] public async Task BurningShipIdentity() => await Agreement("fold(z)^2+c", Fractals.BurningShipId);

    [Fact]
    public async Task CubicMinusZ_ShowsRealStructure()
    {
        var frame = await new LabRenderer().RenderAsync(new LabRenderRequest(
            Compile("z^3-z+c"), "-0.5", "0", "3.5", W, H, Cap));
        int total = W * H;
        int interior = frame.Counts.Count(c => c >= Cap);
        int escaped = total - interior;
        int distinct = frame.Counts.Distinct().Count();
        output.WriteLine($"z^3-z+c: {distinct} distinct counts, {interior} interior, {escaped} escaped");
        Assert.True(distinct > 20, $"only {distinct} distinct counts — looks blank");
        Assert.InRange(interior, total / 20, total * 19 / 20);
        Assert.InRange(escaped, total / 20, total * 19 / 20);
    }
}
