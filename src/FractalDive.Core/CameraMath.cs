using System.Globalization;

namespace FractalDive.Core;

/// <summary>
/// Camera/scene math shared by the app, tools and tests. Scenes are
/// persisted as invariant-culture decimal TEXT. Round 3's interactive
/// camera was System.Decimal (exact to a span of ~1e-28); since Round 4
/// the product camera is <see cref="FractalCamera"/> (BigFloat + strings,
/// exact to ~1e-100). The decimal helpers below remain for the legacy
/// seed hook paths and tests that still use them.
/// </summary>
public static class CameraMath
{
    public const decimal DefaultCenterX = -0.5m;
    public const decimal DefaultCenterY = 0m;
    public const decimal DefaultSpan = 3.5m;

    public static string Dec(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    public static decimal ParseDec(string text) =>
        decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    public static double ZoomForSpan(decimal span) => (double)(DefaultSpan / span);

    /// <summary>
    /// Zoom (DefaultSpan / span) for a span held as a decimal string of any
    /// depth (Round 4). The result is a display/policy scalar only; it is
    /// clamped to 1e308 because the scene store's zoom column is a SQLite
    /// REAL (a true infinity would be stored as NULL there).
    /// </summary>
    public static double ZoomForSpanString(string span)
    {
        double z = (BigFloat.Parse("3.5", 128) / BigFloat.Parse(span, 128)).ToDouble();
        if (double.IsNaN(z)) return 0.0;
        return Math.Min(z, 1e308);
    }

    public static decimal SpanForZoom(double zoom) => DefaultSpan / (decimal)zoom;

    /// <summary>Complex-plane point under a pixel (pixel centers, y down on screen, imaginary up).</summary>
    public static (decimal X, decimal Y) PixelToComplex(
        decimal centerX, decimal centerY, decimal span, int width, int height, double px, double py)
    {
        decimal spanY = span * height / width;
        decimal x = centerX + ((decimal)(px + 0.5) / width - 0.5m) * span;
        decimal y = centerY + (0.5m - (decimal)(py + 0.5) / height) * spanY;
        return (x, y);
    }
}

/// <summary>
/// Automatic iteration ceiling. Formula (documented per Astra §4/§5):
///   cap = clamp(256 + 120 * log10(zoom), 256, 20000),  zoom = DefaultSpan / span.
/// At zoom 1 the cap is 256; at 1e12 it is 1696 (the Round 2 ladder ran 1500
/// at that depth, so the policy sits just above the validated value).
/// </summary>
public static class IterationPolicy
{
    public const int MinCap = 256;
    public const int MaxCap = 20000;

    public static int CapForZoom(double zoom)
    {
        if (zoom <= 1.0) return MinCap;
        double cap = MinCap + 120.0 * Math.Log10(zoom);
        return (int)Math.Clamp(Math.Round(cap), MinCap, MaxCap);
    }

    public static int CapForSpan(decimal span) => CapForZoom(CameraMath.ZoomForSpan(span));
}

/// <summary>
/// Affine transform that maps the currently displayed frame onto the current
/// camera, so the last frame can be stretched/translated instantly during
/// motion before a fresh render lands (Astra §5: "transform the last frame
/// immediately during motion"). The returned (Scale, Tx, Ty) is applied as
/// screen = Scale * framePixel + (Tx, Ty) — i.e. an Avalonia Matrix with
/// M11 = M22 = Scale, OffsetX = Tx, OffsetY = Ty, origin at the top-left.
/// Derivation: with a = curSpan/dispSpan, a displayed-frame pixel q and the
/// current-view pixel p of the same complex point satisfy q = a*p + b, so
/// the render transform is the inverse map p = (q - b) / a.
/// </summary>
public static class FrameTransform
{
    public static (double Scale, double Tx, double Ty) Compute(
        decimal displayedX, decimal displayedY, decimal displayedSpan,
        decimal currentX, decimal currentY, decimal currentSpan,
        int width, int height)
    {
        double a = (double)(currentSpan / displayedSpan);
        double wOverDispSpan = (double)(width / displayedSpan); // == H / dispSpanY
        double bx = wOverDispSpan * (double)(currentX - displayedX)
                    + 0.5 * (a - 1.0) + 0.5 * width * (1.0 - a);
        double by = -wOverDispSpan * (double)(currentY - displayedY)
                    + 0.5 * (a - 1.0) + 0.5 * height * (1.0 - a);
        double scale = 1.0 / a;
        return (scale, -bx / a, -by / a);
    }

    /// <summary>
    /// The same transform computed on BigFloat scene strings (Round 4: the
    /// camera path holds no absolute coordinate in a double or a decimal).
    /// Only the resulting screen-space coefficients (a ratio and pixel
    /// offsets) are narrowed to double, at the very end.
    /// </summary>
    public static (double Scale, double Tx, double Ty) Compute(
        string displayedX, string displayedY, string displayedSpan,
        string currentX, string currentY, string currentSpan,
        int width, int height)
    {
        const int p = 256;
        var dispSpan = BigFloat.Parse(displayedSpan, p);
        var curSpan = BigFloat.Parse(currentSpan, p);
        var a = curSpan / dispSpan;
        var wOverDispSpan = BigFloat.FromInt(width, p) / dispSpan;
        var half = BigFloat.FromDouble(0.5, p);
        var one = BigFloat.FromInt(1, p);
        var bx = wOverDispSpan * (BigFloat.Parse(currentX, p) - BigFloat.Parse(displayedX, p))
                 + half * (a - one)
                 + BigFloat.FromDouble(0.5 * width, p) * (one - a);
        var by = -wOverDispSpan * (BigFloat.Parse(currentY, p) - BigFloat.Parse(displayedY, p))
                 + half * (a - one)
                 + BigFloat.FromDouble(0.5 * height, p) * (one - a);
        var scale = one / a;
        return (scale.ToDouble(), (-(bx / a)).ToDouble(), (-(by / a)).ToDouble());
    }
}
