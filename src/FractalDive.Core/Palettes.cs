namespace FractalDive.Core;

/// <summary>One gradient stop: offset in [0,1], RGB components in [0,1].</summary>
public readonly record struct PaletteStop(double Offset, double R, double G, double B);

/// <summary>
/// A named palette. Coloring is a pure function of the smooth iteration
/// value: t = fract(smooth / Cycle) sampled along the gradient, so switching
/// palettes recolors cached iteration data without re-rendering.
/// </summary>
public sealed record PaletteDef(
    string Id,
    string Name,
    double Cycle,
    (double R, double G, double B) Interior,
    PaletteStop[] Stops);

/// <summary>
/// The user-chosen color for the inside of the set (pixels that never
/// escape). A preference, not part of any palette and not part of the
/// scene: "black" (the classic look; also every palette's built-in
/// interior) or "white" (Cameron's request, Round 13). Applied at
/// colorization time only — iteration data is untouched, so flipping
/// the preference recolors from cache instantly, like a palette switch.
/// </summary>
public static class InteriorColors
{
    public const string BlackId = "black";
    public const string WhiteId = "white";

    public static string Normalize(string? id) =>
        string.Equals(id, WhiteId, StringComparison.OrdinalIgnoreCase) ? WhiteId : BlackId;

    public static (double R, double G, double B) Rgb(string? id) =>
        Normalize(id) == WhiteId ? (1.0, 1.0, 1.0) : (0.0, 0.0, 0.0);
}

public static class Palettes
{
    private static PaletteStop S(double o, double r, double g, double b) => new(o, r, g, b);

    public static readonly PaletteDef Rainbow = new(
        "rainbow", "Rainbow", 36.0, (0, 0, 0),
        [
            S(0.00, 0.45, 0.00, 0.65),
            S(0.14, 0.00, 0.10, 0.85),
            S(0.30, 0.00, 0.45, 1.00),
            S(0.45, 0.00, 0.85, 0.55),
            S(0.58, 0.35, 0.95, 0.00),
            S(0.70, 0.95, 0.85, 0.00),
            S(0.82, 1.00, 0.45, 0.00),
            S(0.92, 0.90, 0.05, 0.05),
            S(1.00, 0.45, 0.00, 0.65),
        ]);

    public static readonly PaletteDef Ocean = new(
        "ocean", "Ocean", 24.0, (0, 0, 0),
        [
            S(0.00, 0.00, 0.02, 0.10),
            S(0.30, 0.00, 0.15, 0.45),
            S(0.55, 0.00, 0.45, 0.75),
            S(0.80, 0.10, 0.80, 0.90),
            S(1.00, 0.90, 1.00, 1.00),
        ]);

    public static readonly PaletteDef Fire = new(
        "fire", "Fire", 24.0, (0, 0, 0),
        [
            S(0.00, 0.05, 0.00, 0.00),
            S(0.30, 0.55, 0.05, 0.00),
            S(0.55, 1.00, 0.35, 0.00),
            S(0.80, 1.00, 0.75, 0.10),
            S(1.00, 1.00, 1.00, 0.90),
        ]);

    public static readonly PaletteDef Mono = new(
        "mono", "Black & White", 16.0, (0, 0, 0),
        [
            S(0.00, 0.00, 0.00, 0.00),
            S(1.00, 1.00, 1.00, 1.00),
        ]);

    public static readonly PaletteDef Contrast = new(
        "contrast", "High Contrast", 2.0, (0, 0, 0),
        [
            S(0.000, 0.00, 0.00, 0.00),
            S(0.499, 0.00, 0.00, 0.00),
            S(0.501, 1.00, 1.00, 1.00),
            S(1.000, 1.00, 1.00, 1.00),
        ]);

    public static IReadOnlyList<PaletteDef> All { get; } = [Rainbow, Ocean, Fire, Mono, Contrast];

    public static PaletteDef Get(string? id) =>
        All.FirstOrDefault(p => p.Id == id) ?? Rainbow;

    /// <summary>Sample the gradient at t in [0,1] (clamped), linear between stops.</summary>
    public static (double R, double G, double B) Sample(PaletteDef palette, double t)
    {
        var stops = palette.Stops;
        if (t <= stops[0].Offset) return (stops[0].R, stops[0].G, stops[0].B);
        for (int i = 1; i < stops.Length; i++)
        {
            if (t > stops[i].Offset) continue;
            var a = stops[i - 1];
            var b = stops[i];
            double span = b.Offset - a.Offset;
            double f = span <= 0 ? 0 : (t - a.Offset) / span;
            return (a.R + (b.R - a.R) * f, a.G + (b.G - a.G) * f, a.B + (b.B - a.B) * f);
        }
        var last = stops[^1];
        return (last.R, last.G, last.B);
    }

    /// <summary>
    /// Colorize iteration data into BGRA pixels (alpha 255). Interior pixels
    /// (count &gt;= cap, or smooth &lt; 0 by the renderer's convention) get the
    /// palette's interior color, unless <paramref name="interiorColorId"/> overrides it.
    /// </summary>
    public static void Colorize(
        ReadOnlySpan<int> counts, ReadOnlySpan<float> smooth, int iterationCap,
        string paletteId, Span<byte> bgra, string? interiorColorId = null)
    {
        var pal = Get(paletteId);
        var interior = interiorColorId is null ? pal.Interior : InteriorColors.Rgb(interiorColorId);
        byte ib = ToByte(interior.B), ig = ToByte(interior.G), ir = ToByte(interior.R);
        int n = counts.Length;
        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            if (counts[i] >= iterationCap || smooth[i] < 0f)
            {
                bgra[o] = ib; bgra[o + 1] = ig; bgra[o + 2] = ir; bgra[o + 3] = 255;
                continue;
            }
            double t = (smooth[i] / pal.Cycle) % 1.0;
            if (t < 0) t += 1.0;
            var (r, g, b) = Sample(pal, t);
            bgra[o] = ToByte(b); bgra[o + 1] = ToByte(g); bgra[o + 2] = ToByte(r); bgra[o + 3] = 255;
        }
    }

    public static byte[] ColorizeToArray(int[] counts, float[] smooth, int iterationCap, string paletteId)
    {
        var bgra = new byte[counts.Length * 4];
        Colorize(counts, smooth, iterationCap, paletteId, bgra);
        return bgra;
    }

    public static byte[] ColorizeToArray(int[] counts, float[] smooth, int iterationCap, string paletteId, string? interiorColorId)
    {
        var bgra = new byte[counts.Length * 4];
        Colorize(counts, smooth, iterationCap, paletteId, bgra, interiorColorId);
        return bgra;
    }

    private static byte ToByte(double v) => (byte)Math.Clamp((int)Math.Round(v * 255.0), 0, 255);
}
