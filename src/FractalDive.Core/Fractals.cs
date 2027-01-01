namespace FractalDive.Core;

/// <summary>How a family's perturbation delta recurrence is derived (Astra review §7).</summary>
public enum PerturbationKind
{
    /// <summary>No perturbation path: direct iteration only, with a documented depth ceiling.</summary>
    None,
    /// <summary>z^2 + c: δ′ = 2Zδ + δ² + Δc.</summary>
    Quadratic,
    /// <summary>conj(z)^2 + c: δ′ = conj(2Zδ + δ²) + Δc.</summary>
    Tricorn,
    /// <summary>z^3 + c: δ′ = 3Z²δ + 3Zδ² + δ³ + Δc.</summary>
    Cubic,
    /// <summary>z^4 + c: δ′ = 4Z³δ + 6Z²δ² + 4Zδ³ + δ⁴ + Δc.</summary>
    Quartic,
    /// <summary>
    /// Burning Ship fold-aware perturbation: per-component signs track the
    /// abs() folds of the reference and pixel orbits across the complex plane.
    /// </summary>
    Fold,
}

/// <summary>
/// One validated fractal family: its default view, its perturbation kind,
/// and the camera floor (minimum horizontal span) that keeps the camera
/// inside the depth range the family's renderer is validated for.
/// MinSpan is a canonical decimal TEXT string, like all scene coordinates.
/// </summary>
public sealed record FractalDef(
    string Id,
    string Name,
    string DefaultCenterX,
    string DefaultCenterY,
    string DefaultSpan,
    PerturbationKind Perturbation,
    string MinSpan,
    string DepthNote,
    bool FlipY = false);

/// <summary>
/// The family registry (Round 4). Julia is deliberately absent: it is the
/// first fast-follow, not part of this round.
/// </summary>
public static class Fractals
{
    public const string MandelbrotId = "mandelbrot";
    public const string TricornId = "tricorn";
    public const string BurningShipId = "burningship";
    public const string Multibrot3Id = "multibrot3";
    public const string Multibrot4Id = "multibrot4";

    public static readonly FractalDef Mandelbrot = new(
        MandelbrotId, "Mandelbrot",
        "-0.5", "0", "3.5",
        PerturbationKind.Quadratic,
        "1e-101",
        "Perturbation validated on the acceptance ladder to zoom 1e100 (span 3.5e-100); " +
        "camera floor 1e-101 leaves headroom past the deepest rung.");

    public static readonly FractalDef Tricorn = new(
        TricornId, "Tricorn",
        "-0.5", "0", "3.5",
        PerturbationKind.Tricorn,
        "1e-101",
        "Round 12: conjugate perturbation in FP64 (span >= 1e-13) and double-double " +
        "(below 1e-13). Acceptance ladder vs the BigFloat oracle: 600/600 samples exact " +
        "at every rung from 3.5e-3 to 3.5e-100 (zoom 1e100) — full Mandelbrot parity; " +
        "camera floor 1e-101 leaves headroom past the deepest rung.");

    public static readonly FractalDef BurningShip = new(
        BurningShipId, "Burning Ship",
        "-0.45", "-0.55", "3.5",
        PerturbationKind.Fold,
        "1e-51",
        "Round 12: fold-aware perturbation (per-step sign tracking makes the delta " +
        "recurrence exact across the abs() folds) in FP64 (span >= 1e-13) and " +
        "double-double (below 1e-13); shallow views use direct FP64. Validated EXACT " +
        "(600/600 samples vs both the BigFloat oracle and a DD-direct oracle) on " +
        "fold-straddling scenes at spans 1e-6, 1e-10, 1e-14, 1e-20, 1e-40 and 1e-50; " +
        "camera floor 1e-51 keeps one order of margin inside the deepest validated " +
        "span. Honest envelope: at maximally chaotic boundary filaments, DD-precision " +
        "orbits decorrelate from exact arithmetic (the two oracles themselves agree " +
        "on as few as 0/600 samples there) — a precision limit of the method, shared " +
        "by every DD renderer, not an implementation gap. Displayed right side up " +
        "(FlipY): the imaginary axis is negated in the pixel mapping, matching the " +
        "canonical reflected orientation; pre-Round-12 saved Burning Ship scenes " +
        "now show the same place right side up (content mirrored vertically).",
        FlipY: true);

    public static readonly FractalDef Multibrot3 = new(
        Multibrot3Id, "Multibrot z³",
        "-0.35", "0", "3.2",
        PerturbationKind.Cubic,
        "1e-101",
        "Round 12: derivative-scaled perturbation (3Z²δ + 3Zδ² + δ³) in FP64 " +
        "(span >= 1e-13) and double-double (below 1e-13). Acceptance ladder vs the " +
        "BigFloat oracle: 600/600 samples exact at every rung from 3.5e-3 to 3.5e-100 " +
        "(zoom 1e100) — full Mandelbrot parity; camera floor 1e-101.");

    public static readonly FractalDef Multibrot4 = new(
        Multibrot4Id, "Multibrot z⁴",
        "-0.35", "0", "3.2",
        PerturbationKind.Quartic,
        "1e-101",
        "Round 12: derivative-scaled perturbation (4Z³δ + 6Z²δ² + 4Zδ³ + δ⁴) in FP64 " +
        "(span >= 1e-13) and double-double (below 1e-13). Acceptance ladder vs the " +
        "BigFloat oracle: 600/600 samples exact at every rung from 3.5e-3 to 3.5e-100 " +
        "(zoom 1e100) except one chaos-witnessed graze at 3.5e-14 (a pixel whose count " +
        "DD-direct iteration also cannot reproduce — 1881 vs the exact 1894 — so the " +
        "orbit is chaotic beyond DD resolution there); camera floor 1e-101.");

    public static IReadOnlyList<FractalDef> All { get; } =
        [Mandelbrot, Tricorn, BurningShip, Multibrot3, Multibrot4];

    private static readonly Dictionary<string, FractalDef> ById =
        All.ToDictionary(f => f.Id, StringComparer.Ordinal);

    public static bool IsKnown(string id) => id is not null && ById.ContainsKey(id);

    /// <summary>Look up a family; unknown ids fall back to Mandelbrot (scenes are user data).</summary>
    public static FractalDef Get(string? id) =>
        id is not null && ById.TryGetValue(id, out var def) ? def : Mandelbrot;
}
