using System.IO.Compression;
using FractalDive.Core;

namespace FractalDive.Tests;

/// <summary>Round 3 coloring + thumbnail encoding tests.</summary>
public class PalettePngTests
{
    [Fact]
    public void Colorize_InteriorIsPaletteInterior_AndEscapedIsColored()
    {
        int[] counts = [3, 1000];
        float[] smooth = [3.5f, -1f];
        var bgra = Palettes.ColorizeToArray(counts, smooth, 1000, "rainbow");
        // Escaped pixel: some color, opaque.
        Assert.Equal(255, bgra[3]);
        // Interior pixel: rainbow's interior is black, opaque.
        Assert.Equal([0, 0, 0, 255], bgra[4..8]);
    }

    [Fact]
    public void Colorize_PaletteSwitch_RecolorsSameIterationData()
    {
        int[] counts = [10, 25, 40, 77];
        float[] smooth = [10.3f, 25.8f, 40.1f, 77.5f];
        var rainbow = Palettes.ColorizeToArray(counts, smooth, 1000, "rainbow");
        var ocean = Palettes.ColorizeToArray(counts, smooth, 1000, "ocean");
        Assert.NotEqual(rainbow, ocean);
        var rainbowAgain = Palettes.ColorizeToArray(counts, smooth, 1000, "rainbow");
        Assert.Equal(rainbow, rainbowAgain); // deterministic: pure recolor
    }

    [Fact]
    public void AllPalettes_HaveUniqueIds_AndValidStops()
    {
        Assert.True(Palettes.All.Count >= 4);
        Assert.Equal(Palettes.All.Count, Palettes.All.Select(p => p.Id).Distinct().Count());
        foreach (var p in Palettes.All)
        {
            Assert.True(p.Cycle > 0);
            Assert.True(p.Stops.Length >= 2);
            Assert.Equal(0.0, p.Stops[0].Offset);
            Assert.Equal(1.0, p.Stops[^1].Offset);
        }
        Assert.Equal("rainbow", Palettes.Get("nonsense").Id); // unknown id falls back
    }

    [Fact]
    public void Png_RoundTrips_StructureAndPixels()
    {
        const int w = 4, h = 3;
        var bgra = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            bgra[i * 4] = (byte)(10 + i);     // B
            bgra[i * 4 + 1] = (byte)(40 + i); // G
            bgra[i * 4 + 2] = (byte)(70 + i); // R
            bgra[i * 4 + 3] = 255;
        }
        byte[] png = PngWriter.EncodeBgra(w, h, bgra);

        // Signature
        Assert.Equal([137, 80, 78, 71, 13, 10, 26, 10], png[..8]);
        // IHDR dimensions (bytes 16..24, big-endian)
        Assert.Equal(w, (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19]);
        Assert.Equal(h, (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23]);

        // Extract and inflate IDAT; scanlines must be h * (1 + 3w) bytes.
        var idat = ExtractChunk(png, "IDAT");
        using var zlib = new ZLibStream(new MemoryStream(idat), CompressionMode.Decompress);
        using var rawMs = new MemoryStream();
        zlib.CopyTo(rawMs);
        byte[] raw = rawMs.ToArray();
        Assert.Equal(h * (1 + 3 * w), raw.Length);
        for (int y = 0; y < h; y++)
        {
            Assert.Equal(0, raw[y * (1 + 3 * w)]); // filter: none
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                int o = y * (1 + 3 * w) + 1 + x * 3;
                Assert.Equal((byte)(70 + i), raw[o]);     // R
                Assert.Equal((byte)(40 + i), raw[o + 1]); // G
                Assert.Equal((byte)(10 + i), raw[o + 2]); // B
            }
        }
    }

    private static byte[] ExtractChunk(byte[] png, string type)
    {
        int pos = 8;
        while (pos < png.Length)
        {
            int len = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
            string t = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            if (t == type)
                return png.AsSpan(pos + 8, len).ToArray();
            pos += 12 + len;
        }
        throw new InvalidOperationException($"chunk {type} not found");
    }
}
