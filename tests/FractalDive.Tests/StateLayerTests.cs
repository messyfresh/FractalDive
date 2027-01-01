using System.Globalization;
using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>
/// Round 3 state-layer tests: history semantics (push/undo/redo/truncate/
/// jump/amend), reset reversibility, spots, preferences, backup, pruning.
/// </summary>
public class StateLayerTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "fractaldivetests", Guid.NewGuid().ToString("N"));

    public StateLayerTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string DbPath(string name) => Path.Combine(_dir, name);

    private static SceneSnapshot Scene(string x, string y, string span, string palette = "rainbow") =>
        new(x, y, span, CameraMath.ZoomForSpan(CameraMath.ParseDec(span)),
            "mandelbrot", palette, "auto", 1);

    private static readonly SceneSnapshot Home =
        Scene("-0.5", "0", "3.5");
    private static readonly SceneSnapshot Deep =
        Scene("-0.743643887037151", "0.131825904205330", "0.000000003");
    private static readonly SceneSnapshot Other =
        Scene("-0.16", "0.65", "0.05", "ocean");

    [Fact]
    public void History_PushUndoRedo_WalksEntries()
    {
        using var store = new SceneStore(DbPath("hist.db"));
        store.CommitHistoryEntry(Home, "home", null);
        store.CommitHistoryEntry(Deep, "zoom", null);
        store.CommitHistoryEntry(Other, "zoom", null);

        Assert.Equal(Other, store.LoadCurrent());
        Assert.Equal(Deep, store.Undo());
        Assert.Equal(Deep, store.LoadCurrent());
        Assert.Equal(Home, store.Undo());
        Assert.Null(store.Undo());
        Assert.Equal(Deep, store.Redo());
        Assert.Equal(Other, store.Redo());
        Assert.Null(store.Redo());
        Assert.Equal(Other, store.LoadCurrentHistoryScene());
    }

    [Fact]
    public void Commit_AfterUndo_TruncatesRedoTail()
    {
        using var store = new SceneStore(DbPath("trunc.db"));
        store.CommitHistoryEntry(Home, "home", null);
        store.CommitHistoryEntry(Deep, "zoom", null);
        store.CommitHistoryEntry(Other, "zoom", null);
        Assert.Equal(Deep, store.Undo());

        var replacement = Scene("-0.7", "0.2", "0.5");
        long id = store.CommitHistoryEntry(replacement, "pan", null);

        Assert.Null(store.Redo());
        Assert.Equal(id, store.CurrentHistoryEntryId);
        var kinds = store.GetHistory().Select(e => e.Scene).ToArray();
        Assert.Equal([Home, Deep, replacement], kinds);
    }

    [Fact]
    public void Reset_IsReversible_ThroughUndo()
    {
        using var store = new SceneStore(DbPath("reset.db"));
        store.CommitHistoryEntry(Home, "home", null);
        store.CommitHistoryEntry(Deep, "zoom", null);

        // Reset View: a normal committed entry back at the default framing.
        store.CommitHistoryEntry(Home, "reset", null);
        Assert.Equal(Home, store.LoadCurrent());

        // One Undo restores the deep view with EXACT string-equal coordinates.
        var back = store.Undo();
        Assert.NotNull(back);
        Assert.Equal(Deep.CenterX, back!.CenterX);
        Assert.Equal(Deep.CenterY, back.CenterY);
        Assert.Equal(Deep.HorizontalSpan, back.HorizontalSpan);
        Assert.Equal(Deep, back);
    }

    [Fact]
    public void Amend_RewritesCurrentEntry_WithoutNewEntry()
    {
        using var store = new SceneStore(DbPath("amend.db"));
        store.CommitHistoryEntry(Home, "home", null);
        var recolored = Home with { PaletteId = "ocean" };
        store.AmendCurrentHistoryEntry(recolored, null);

        Assert.Equal(1, store.HistoryCount);
        Assert.Equal(recolored, store.LoadCurrentHistoryScene());
        Assert.Equal(recolored, store.LoadCurrent());
        Assert.Null(store.Undo());
    }

    [Fact]
    public void JumpToHistory_ThenCommit_Truncates()
    {
        using var store = new SceneStore(DbPath("jump.db"));
        long homeId = store.CommitHistoryEntry(Home, "home", null);
        store.CommitHistoryEntry(Deep, "zoom", null);
        store.CommitHistoryEntry(Other, "zoom", null);

        Assert.Equal(Home, store.JumpToHistory(homeId));
        var fresh = Scene("-1.1", "0.1", "1.25");
        store.CommitHistoryEntry(fresh, "pan", null);
        Assert.Equal([Home, fresh], store.GetHistory().Select(e => e.Scene).ToArray());
    }

    [Fact]
    public void Spot_SaveLoadDelete_RoundTrips_AndSurvivesHistoryPrune()
    {
        using var store = new SceneStore(DbPath("spots.db"));
        byte[] thumb = [9, 8, 7, 6];
        long spotId = store.SaveSpot("Seahorse", Deep, thumb);

        var spots = store.ListSpots();
        Assert.Single(spots);
        Assert.Equal(spotId, spots[0].Id);
        Assert.Equal("Seahorse", spots[0].Name);
        Assert.Equal(Deep, spots[0].Scene);
        Assert.Equal(thumb, spots[0].ThumbnailPng);

        for (int i = 0; i < 12; i++)
            store.CommitHistoryEntry(Scene("-0.5", "0",
                (3.5 - i * 0.1).ToString("F2", CultureInfo.InvariantCulture)), "zoom", null);
        store.PruneHistory(3);
        Assert.Single(store.ListSpots());
        Assert.Equal(Deep, store.ListSpots()[0].Scene);

        store.DeleteSpot(spotId);
        Assert.Empty(store.ListSpots());
    }

    [Fact]
    public void WheelSpeed_Preference_PersistsAcrossRestart_AndIgnoresUndo()
    {
        var db = DbPath("wheel.db");
        using (var store = new SceneStore(db))
        {
            store.SetPreference("wheel_factor_per_notch", "2.75");
            store.CommitHistoryEntry(Home, "home", null);
            store.CommitHistoryEntry(Deep, "zoom", null);
            store.Undo();
            Assert.Equal("2.75", store.GetPreference("wheel_factor_per_notch"));
        }
        using (var reopened = new SceneStore(db))
        {
            Assert.Equal("2.75", reopened.GetPreference("wheel_factor_per_notch"));
            int snaps = reopened.SnapshotCount;
            reopened.SetPreference("wheel_factor_per_notch", "1.5");
            Assert.Equal(snaps, reopened.SnapshotCount); // prefs never create snapshots
        }
    }

    [Fact]
    public void Backup_ProducesOpenableCopy_WithCurrentScene()
    {
        var db = DbPath("main.db");
        var backup = DbPath("backup.db");
        using (var store = new SceneStore(db))
        {
            store.CommitHistoryEntry(Deep, "zoom", null);
            store.BackupTo(backup);
        }
        Assert.True(File.Exists(backup));
        using var copy = new SceneStore(backup);
        Assert.Equal(Deep, copy.LoadCurrent());
    }

    [Fact]
    public void PruneHistory_NeverDeletesCurrentEntry()
    {
        using var store = new SceneStore(DbPath("prune.db"));
        long secondId = 0;
        for (int i = 0; i < 10; i++)
        {
            long id = store.CommitHistoryEntry(
                Scene("-0.5", "0", (100 - i).ToString()), "zoom", null);
            if (i == 1) secondId = id;
        }
        store.JumpToHistory(secondId);
        store.PruneHistory(3);
        Assert.Equal(secondId, store.CurrentHistoryEntryId);
        Assert.NotNull(store.LoadCurrentHistoryScene());
        Assert.True(store.HistoryCount <= 4);
    }

    [Fact]
    public void Thumbnails_RoundTrip_ThroughHistory()
    {
        using var store = new SceneStore(DbPath("thumb.db"));
        byte[] png1 = [1, 2, 3];
        byte[] png2 = [4, 5, 6, 7];
        store.CommitHistoryEntry(Home, "home", png1);
        store.CommitHistoryEntry(Deep, "zoom", png2);
        var history = store.GetHistory();
        Assert.Equal(png1, history[0].ThumbnailPng);
        Assert.Equal(png2, history[1].ThumbnailPng);
        byte[] png3 = [8, 8];
        store.UpdateCurrentEntryThumbnail(png3);
        Assert.Equal(png3, store.GetHistory()[1].ThumbnailPng);
    }
}
