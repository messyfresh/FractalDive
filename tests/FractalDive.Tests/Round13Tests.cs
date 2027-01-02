using FractalDive.Core;
using FractalDive.Core.Lab;

namespace FractalDive.Tests;

/// <summary>
/// Round 13: the Inside color preference. Interior (in-set) pixels take
/// the chosen color at colorization time; iteration data never changes,
/// so toggling recolors from cache exactly like a palette switch.
/// </summary>
public class InteriorColorTests
{
    // counts[1] hits the cap and smooth[1] < 0: interior by both rules.
    private static readonly int[] Counts = [3, 1000, 42];
    private static readonly float[] Smooth = [3.5f, -1f, 42.25f];

    [Fact]
    public void Colorize_InteriorBlack_IsDefault_AndExactlyBlack()
    {
        var byDefault = Palettes.ColorizeToArray(Counts, Smooth, 1000, "rainbow");
        var explicitBlack = Palettes.ColorizeToArray(Counts, Smooth, 1000, "rainbow", InteriorColors.BlackId);
        Assert.Equal(byDefault, explicitBlack);
        Assert.Equal([0, 0, 0, 255], byDefault[4..8]);
    }

    [Fact]
    public void Colorize_InteriorWhite_IsExactlyWhite_AndEscapedPixelsUnchanged()
    {
        var black = Palettes.ColorizeToArray(Counts, Smooth, 1000, "rainbow", InteriorColors.BlackId);
        var white = Palettes.ColorizeToArray(Counts, Smooth, 1000, "rainbow", InteriorColors.WhiteId);
        Assert.Equal([255, 255, 255, 255], white[4..8]);
        // Escaped pixels (0 and 2) are byte-identical: only interior changed.
        Assert.Equal(black[0..4], white[0..4]);
        Assert.Equal(black[8..12], white[8..12]);
    }

    [Fact]
    public void Colorize_InteriorChoice_AppliesToEveryPalette()
    {
        foreach (var pal in Palettes.All)
        {
            var black = Palettes.ColorizeToArray(Counts, Smooth, 1000, pal.Id, InteriorColors.BlackId);
            var white = Palettes.ColorizeToArray(Counts, Smooth, 1000, pal.Id, InteriorColors.WhiteId);
            Assert.Equal([0, 0, 0, 255], black[4..8]);
            Assert.Equal([255, 255, 255, 255], white[4..8]);
            Assert.Equal(black[0..4], white[0..4]); // escaped unchanged
            Assert.Equal(black[8..12], white[8..12]);
        }
    }

    [Fact]
    public void InteriorColors_Normalize_FallsBackToBlack()
    {
        Assert.Equal("black", InteriorColors.Normalize(null));
        Assert.Equal("black", InteriorColors.Normalize("nonsense"));
        Assert.Equal("white", InteriorColors.Normalize("white"));
        Assert.Equal("black", InteriorColors.Normalize("black"));
    }
}

public class InteriorPreferencePersistenceTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "fractaldivetests", Guid.NewGuid().ToString("N"));
    public InteriorPreferencePersistenceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    [Fact]
    public void MainStore_InteriorPreference_SurvivesReopen_AndDefaultsUnset()
    {
        string db = Path.Combine(_dir, "state.db");
        using (var store = new SceneStore(db))
        {
            Assert.Null(store.GetPreference("interior_color")); // unset -> Black by Normalize
            store.SetPreference("interior_color", "white");
        }
        using (var reopened = new SceneStore(db))
            Assert.Equal("white", reopened.GetPreference("interior_color"));
    }

    [Fact]
    public void LabSession_InteriorPreference_SurvivesReopen()
    {
        string db = Path.Combine(_dir, "lab.db");
        using (var lab = new LabSession(db))
        {
            Assert.Null(lab.GetPreference("interior_color"));
            lab.SetPreference("interior_color", "white");
        }
        using (var reopened = new LabSession(db))
            Assert.Equal("white", reopened.GetPreference("interior_color"));
    }
}

[Collection("GpuTests")]
public class Round13RenderTests
{
    [Theory]
    [InlineData("mandelbrot")]
    [InlineData("burningship")]
    public async Task RenderedFrame_InteriorPixels_TakeTheChosenColor(string familyId)
    {
        const int W = 96, H = 54, cap = 300;
        var req = new RenderRequest("0", "0", "3.5", W, H, cap, RenderQuality.Final, familyId);
        var frame = await new ComputeSharpRenderer().RenderAsync(req);
        int interior = 0;
        for (int i = 0; i < frame.Counts.Length; i++)
            if (frame.Counts[i] >= cap || frame.Smooth[i] < 0f) interior++;
        Assert.True(interior > 100, $"{familyId}: expected a view with real interior, got {interior}");

        var black = Palettes.ColorizeToArray(frame.Counts, frame.Smooth, cap, "rainbow", InteriorColors.BlackId);
        var white = Palettes.ColorizeToArray(frame.Counts, frame.Smooth, cap, "rainbow", InteriorColors.WhiteId);
        for (int i = 0; i < frame.Counts.Length; i++)
        {
            int o = i * 4;
            if (frame.Counts[i] >= cap || frame.Smooth[i] < 0f)
            {
                Assert.Equal([0, 0, 0, 255], black[o..(o + 4)]);
                Assert.Equal([255, 255, 255, 255], white[o..(o + 4)]);
            }
            else
            {
                Assert.Equal(black[o..(o + 4)], white[o..(o + 4)]);
            }
        }
    }
}
