namespace FractalDive.Core;

/// <summary>
/// The interactive camera (Round 4). Center and span live ONLY as
/// <see cref="BigFloat"/> values and canonical decimal strings — no double
/// ever holds an absolute coordinate anywhere in the camera path (the
/// Round 4 audit rule). Doubles appear solely as pixel offsets, screen-space
/// ratios, span logarithms and zoom factors, none of which are coordinates.
///
/// Precision is derived from the span: enough bits to resolve a pixel pitch
/// with a wide margin, growing as the view deepens (256 bits at ordinary
/// zooms, ~540 bits at span 1e-100, capped at 4096). The stored strings are
/// the source of truth: a camera restored from a scene reproduces its
/// strings verbatim until a gesture actually moves it; a mutation
/// reformats the strings at the working precision's round-trip digit count
/// (ceil(bits × log10 2) + 2, the same rule as double's 17 digits).
/// </summary>
public sealed class FractalCamera
{
    private BigFloat _cx, _cy, _span;
    private int _precision;

    public string CenterXString { get; private set; } = "0";
    public string CenterYString { get; private set; } = "0";
    public string SpanString { get; private set; } = "1";
    public bool FlipY { get; private set; }

    public BigFloat CenterX => _cx;
    public BigFloat CenterY => _cy;
    public BigFloat Span => _span;
    public int Precision => _precision;

    private FractalCamera() { }

    /// <summary>
    /// Working precision for a span: bits to resolve the span itself
    /// (log2(1/span) when deep) plus 224 bits of sub-pixel and
    /// error-amplification margin, clamped to [256, 4096].
    /// </summary>
    public static int PrecisionForSpan(BigFloat span)
    {
        double need = Math.Max(0.0, -span.Log2Approx());
        return Math.Clamp((int)Math.Ceiling(need) + 224, 256, 4096);
    }

    private static int DigitsFor(int precision) =>
        (int)Math.Ceiling(precision * Math.Log10(2.0)) + 2;

    public static FractalCamera FromStrings(string centerX, string centerY, string span) =>
        FromStrings(centerX, centerY, span, false);

    public static FractalCamera FromStrings(string centerX, string centerY, string span, bool flipY)
    {
        int precision = PrecisionForSpan(BigFloat.Parse(span, 512));
        return new FractalCamera
        {
            _precision = precision,
            _cx = BigFloat.Parse(centerX, precision),
            _cy = BigFloat.Parse(centerY, precision),
            _span = BigFloat.Parse(span, precision),
            CenterXString = centerX,
            CenterYString = centerY,
            SpanString = span,
            FlipY = flipY,
        };
    }

    public static FractalCamera FromScene(SceneSnapshot scene) =>
        FromStrings(scene.CenterX, scene.CenterY, scene.HorizontalSpan,
            Fractals.Get(scene.FractalId).FlipY);

    /// <summary>Create a camera using the same span-based precision and formatting as a live gesture.</summary>
    public static FractalCamera FromValues(BigFloat cx, BigFloat cy, BigFloat span)
    {
        var camera = new FractalCamera();
        camera.SetValues(cx, cy, span);
        return camera;
    }

    /// <summary>Deep copy (BigFloat is immutable; strings are shared safely).</summary>
    public FractalCamera Clone() => new()
    {
        _precision = _precision,
        _cx = _cx,
        _cy = _cy,
        _span = _span,
        CenterXString = CenterXString,
        CenterYString = CenterYString,
        SpanString = SpanString,
        FlipY = FlipY,
    };

    public void CopyFrom(FractalCamera other)
    {
        _precision = other._precision;
        _cx = other._cx;
        _cy = other._cy;
        _span = other._span;
        CenterXString = other.CenterXString;
        CenterYString = other.CenterYString;
        SpanString = other.SpanString;
        FlipY = other.FlipY;
    }

    private void SetValues(BigFloat cx, BigFloat cy, BigFloat span)
    {
        int precision = PrecisionForSpan(span);
        int digits = DigitsFor(precision);
        string xs = cx.ToDecimalString(digits);
        string ys = cy.ToDecimalString(digits);
        string ss = span.ToDecimalString(digits);
        _precision = precision;
        _cx = BigFloat.Parse(xs, precision);
        _cy = BigFloat.Parse(ys, precision);
        _span = BigFloat.Parse(ss, precision);
        CenterXString = xs;
        CenterYString = ys;
        SpanString = ss;
    }

    /// <summary>Exact span on the vertical axis: span × height / width, in BigFloat.</summary>
    public BigFloat SpanY(int viewWidth, int viewHeight) =>
        _span * BigFloat.FromInt(viewHeight, _precision) / BigFloat.FromInt(viewWidth, _precision);

    /// <summary>
    /// The complex point under a pixel. The pixel factors are screen-space
    /// ratios (doubles in [−0.5, 0.5]); they are lifted exactly into BigFloat
    /// before touching the center, so no absolute coordinate is ever formed
    /// in a double.
    /// </summary>
    public (BigFloat X, BigFloat Y) PixelToComplex(double px, double py, int viewWidth, int viewHeight)
    {
        double fx = (px + 0.5) / viewWidth - 0.5;
        double fy = 0.5 - (py + 0.5) / viewHeight;
        if (FlipY) fy = -fy;
        return (_cx + _span * BigFloat.FromDouble(fx, _precision),
                _cy + SpanY(viewWidth, viewHeight) * BigFloat.FromDouble(fy, _precision));
    }

    /// <summary>
    /// Pan by a pixel delta, with the Round 3 camera's semantics: the pitch
    /// is span / viewWidth on both axes (square pixels); center moves
    /// opposite the drag in x and with the drag in y (screen coordinates).
    /// </summary>
    public void PanByPixels(double dxPx, double dyPx, int viewWidth)
    {
        var pitch = _span / BigFloat.FromInt(viewWidth, _precision);
        var dx = BigFloat.FromDouble(dxPx, _precision) * pitch;
        var dy = BigFloat.FromDouble(dyPx, _precision) * pitch;
        SetValues(_cx - dx, FlipY ? _cy - dy : _cy + dy, _span);
    }

    /// <summary>
    /// Change the span while keeping the anchor's complex point fixed under
    /// its pixel (cursor-centered zoom, Astra §5).
    /// </summary>
    public void ZoomKeepingAnchor(BigFloat anchorX, BigFloat anchorY, double px, double py,
        int viewWidth, int viewHeight, BigFloat newSpan)
    {
        double fx = (px + 0.5) / viewWidth - 0.5;
        double fy = 0.5 - (py + 0.5) / viewHeight;
        if (FlipY) fy = -fy;
        var newSpanY = newSpan * BigFloat.FromInt(viewHeight, _precision)
                     / BigFloat.FromInt(viewWidth, _precision);
        var cx = anchorX - newSpan * BigFloat.FromDouble(fx, _precision);
        var cy = anchorY - newSpanY * BigFloat.FromDouble(fy, _precision);
        SetValues(cx, cy, newSpan);
    }

    /// <summary>Span scaled by 2^(−log2Delta); the multiplier is a ratio, lifted exactly.</summary>
    public BigFloat SpanScaledByLog2(double log2Delta) =>
        _span * BigFloat.FromDouble(Math.Pow(2.0, -log2Delta), _precision);

    /// <summary>A span given directly by its log2 (animation intermediates; ratio-space only).</summary>
    public BigFloat SpanFromLog2(double log2Span) =>
        BigFloat.FromDouble(Math.Pow(2.0, log2Span), _precision);

    /// <summary>Zoom relative to the global default span (3.5), as in Rounds 2–3.</summary>
    public double ZoomRatio()
    {
        double z = (BigFloat.Parse("3.5", _precision) / _span).ToDouble();
        return double.IsFinite(z) ? z : 1e308;
    }

    public double Log2Span() => _span.Log2Approx();

    /// <summary>Compare the span against a canonical-string bound (family camera floors).</summary>
    public bool SpanIsBelow(string spanText) =>
        _span.CompareTo(BigFloat.Parse(spanText, _precision)) < 0;

    public bool SpanIsAbove(string spanText) =>
        _span.CompareTo(BigFloat.Parse(spanText, _precision)) > 0;
}
