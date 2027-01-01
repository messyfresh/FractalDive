using FractalDive.Core;
using Microsoft.Data.Sqlite;

namespace FractalDive.Tests;

/// <summary>
/// Round 4 camera tests: the interactive camera must stay exact at spans
/// where a double (or decimal) center would collapse adjacent pixels.
/// </summary>
public class FractalCameraTests
{
    [Fact]
    public void FromStringsKeepsSceneStringsVerbatim()
    {
        // No mutation yet: strings must round-trip untouched (this is what
        // makes kill-test restore string-exact).
        var cam = FractalCamera.FromStrings("-0.743643887037151", "0.131825904205330", "3.5e-100");
        Assert.Equal("-0.743643887037151", cam.CenterXString);
        Assert.Equal("0.131825904205330", cam.CenterYString);
        Assert.Equal("3.5e-100", cam.SpanString);
    }

    [Fact]
    public void AdjacentPixelsStayDistinctAtSpan1e100()
    {
        var cam = FractalCamera.FromStrings("-0.5", "0", "3.5e-100");
        var (x0, _) = cam.PixelToComplex(960, 540, 1920, 1080);
        var (x1, _) = cam.PixelToComplex(961, 540, 1920, 1080);
        Assert.NotEqual(x0.ToDecimalString(120), x1.ToDecimalString(120));
    }

    [Fact]
    public void PanByOneViewWidthMovesCenterByExactlyOneSpan()
    {
        var cam = FractalCamera.FromStrings("-0.75", "0.1", "3.5e-50");
        cam.PanByPixels(1920, 0, 1920);
        const int bits = 1024;
        var moved = BigFloat.Parse("-0.75", bits) - BigFloat.Parse(cam.CenterXString, bits);
        var span = BigFloat.Parse("3.5e-50", bits);
        Assert.Equal(span.ToDecimalString(12), moved.ToDecimalString(12));
        // Y untouched numerically (ToDecimalString trims trailing zeros).
        Assert.Equal("0.1",
            BigFloat.Parse(cam.CenterYString, bits).ToDecimalString(12));
    }

    [Fact]
    public void ZoomKeepingAnchorKeepsAnchorPixelFixed()
    {
        var cam = FractalCamera.FromStrings("-0.743643887037151", "0.131825904205330", "3.5e-30");
        var (ax, ay) = cam.PixelToComplex(300, 200, 1920, 1080);
        var newSpan = cam.Span * BigFloat.FromDouble(1e-6, cam.Span.Precision);
        cam.ZoomKeepingAnchor(ax, ay, 300, 200, 1920, 1080, newSpan);
        var (bx, by) = cam.PixelToComplex(300, 200, 1920, 1080);
        Assert.Equal(ax.ToDecimalString(15), bx.ToDecimalString(15));
        Assert.Equal(ay.ToDecimalString(15), by.ToDecimalString(15));
        double ratio = (cam.Span / BigFloat.Parse("3.5e-30", 1024)).ToDouble();
        Assert.InRange(ratio, 1e-6 * (1 - 1e-9), 1e-6 * (1 + 1e-9));
    }

    [Fact]
    public void Log2SpanRoundTrips()
    {
        var cam = FractalCamera.FromStrings("-0.5", "0", "3.5e-40");
        var back = cam.SpanFromLog2(cam.Log2Span());
        double ratio = (back / cam.Span).ToDouble();
        Assert.InRange(ratio, 1 - 1e-9, 1 + 1e-9);
    }

    [Fact]
    public void ZoomRatioReachesDeepZooms()
    {
        Assert.Equal(1.0, FractalCamera.FromStrings("-0.5", "0", "3.5").ZoomRatio());
        // Zoom is relative to the default span 3.5: span 3.5e-100 is zoom 1e100.
        double z = FractalCamera.FromStrings("-0.5", "0", "3.5e-100").ZoomRatio();
        Assert.InRange(z / 1e100, 1 - 1e-12, 1 + 1e-12);
    }
}

/// <summary>
/// Round 4 store checks: scenes carry family ids and deep decimal strings;
/// a database written by the current schema must reopen intact (the live
/// Round 3 database migration is verified separately via --inspect-db).
/// </summary>
public class StoreFamilyMigrationTests
{
    [Fact]
    public void StoreRoundTripsFamilyAndDeepScenes()
    {
        string dir = Path.Combine(Path.GetTempPath(), "fd-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "state.db");
        try
        {
            var deep = new SceneSnapshot(
                "-0.7436438870371512345678901234567890123456789012345678901234567890123456789012345678901234567890123456789",
                "0.13182590420533012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789",
                "3.5e-100", 3.5e100, "tricorn", "ocean", "auto", 1);
            var ship = new SceneSnapshot("-0.45", "-0.55", "3.5", 1.0,
                "burningship", "rainbow", "auto", 1);
            using (var store = new SceneStore(path))
            {
                store.SaveScene(deep);
                store.CommitHistoryEntry(deep, "test", null);
                store.SaveSpot("deep tricorn", deep, null);
                store.SaveSpot("ship home", ship, null);
            }
            SqliteConnection.ClearAllPools(); // release the pooled file handle
            using (var store = new SceneStore(path))
            {
                var cur = store.LoadCurrent();
                Assert.NotNull(cur);
                Assert.Equal(deep.CenterX, cur!.CenterX);
                Assert.Equal(deep.CenterY, cur.CenterY);
                Assert.Equal(deep.HorizontalSpan, cur.HorizontalSpan);
                Assert.Equal("tricorn", cur.FractalId);
                Assert.Equal(1, store.HistoryCount);
                var spots = store.ListSpots();
                Assert.Equal(2, spots.Count);
                Assert.Equal("3.5e-100",
                    spots.Single(s => s.Name == "deep tricorn").Scene.HorizontalSpan);
                Assert.Equal("burningship",
                    spots.Single(s => s.Name == "ship home").Scene.FractalId);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }
}
