namespace FractalDive.Core.Lab;

/// <summary>Outcome of <see cref="LabSession.TryApply"/>.</summary>
public sealed record LabApplyResult(bool Success, string? Error, int ErrorPosition);

/// <summary>
/// The Equation Lab's state: one current equation, its own camera, and its
/// own history — in its OWN SceneStore database file (StatePaths.LabDbPath),
/// never the main explorer's store. The Lab cannot read, write, or corrupt
/// main state by construction: it never opens the main database, and the
/// main app never opens this one. (Proven by the Round 6 isolation tests,
/// including a killed-mid-transaction crash against this file.)
///
/// Why the zoom cap is span 1e-6: the Lab renders by direct FP64 iteration
/// (no perturbation — Astra review §7). At the cap, a 1920-wide view has a
/// pixel pitch of ~5.2e-10 while a double's ulp at |c| &lt;= 4 is ~8.9e-16:
/// roughly 6e5 ulps per pixel, so every pixel's parameter is exact to far
/// below one pixel and direct iteration is the ground truth. Deeper than
/// that, direct FP64 would start lying — and deep zoom is what the main
/// explorer's perturbation engine is for.
///
/// Applying a new equation starts a FRESH Lab history (history entries are
/// views of one equation; mixing equations in one filmstrip would render
/// the wrong fractal for old entries). A failed apply changes nothing but
/// the remembered draft: the last-good equation, camera, and history stay
/// exactly as they were.
/// </summary>
public sealed class LabSession : IDisposable
{
    /// <summary>Scene fractal id used for every Lab scene.</summary>
    public const string LabFractalId = "lab";

    /// <summary>The Lab zoom cap: horizontal span may not go below 1e-6.</summary>
    public const string MinSpan = "0.000001";

    /// <summary>Ceiling shared with the main camera (span may not exceed 100).</summary>
    public const string MaxSpan = "100";

    public const string DefaultCenterX = "-0.5";
    public const string DefaultCenterY = "0";
    public const string DefaultSpan = "3.5";
    public const string DefaultEquation = "z^2+c";

    private const string EquationPrefKey = "lab_equation";
    private const string DraftPrefKey = "lab_draft";

    /// <summary>One-tap example equations (the brief's list).</summary>
    public static IReadOnlyList<string> Examples { get; } =
        ["z^2+c", "z^3+c", "z^3-z+c", "z^4+c", "z^2+z+c"];

    private readonly SceneStore _store;
    private LabProgram _program;
    private FractalCamera _camera;
    private string _paletteId = Palettes.Rainbow.Id;

    public LabSession(string labDbPath)
    {
        _store = new SceneStore(labDbPath);

        // Last-good equation: whatever was stored when it was applied (it
        // was validated then). If anything about it fails to rebuild, heal
        // back to the default rather than opening a broken Lab.
        string stored = _store.GetPreference(EquationPrefKey) ?? DefaultEquation;
        _program = CompileOrDefault(stored, out string canonical);
        _equationCanonical = canonical;

        var scene = _store.LoadCurrent();
        if (scene is not null && scene.FractalId == LabFractalId)
        {
            _camera = FractalCamera.FromScene(scene);
            _paletteId = scene.PaletteId;
        }
        else
        {
            _camera = DefaultCamera();
            if (_store.HistoryCount == 0)
                _store.CommitHistoryEntry(CurrentScene(), "lab", null);
            else
                _store.SaveScene(CurrentScene());
        }
    }

    public static LabSession OpenDefault()
    {
        Directory.CreateDirectory(StatePaths.StateDirectory);
        return new LabSession(StatePaths.LabDbPath);
    }

    private string _equationCanonical;

    /// <summary>The compiled last-good equation.</summary>
    public LabProgram Program => _program;

    /// <summary>Canonical text of the last-good equation (what is on screen).</summary>
    public string EquationText => _equationCanonical;

    /// <summary>The Lab camera. Gestures mutate it; call Checkpoint during
    /// movement and CommitGesture at gesture end, like the main explorer.</summary>
    public FractalCamera Camera => _camera;

    public string PaletteId
    {
        get => _paletteId;
        set
        {
            if (value == _paletteId) return;
            _paletteId = value;
            // A palette change is not a gesture: amend the current entry.
            _store.AmendCurrentHistoryEntry(CurrentScene(), null);
        }
    }

    /// <summary>The draft equation text, remembered separately (Astra §7):
    /// it survives failed applies and Lab exits, in the Lab store only.</summary>
    public string DraftText
    {
        get => _store.GetPreference(DraftPrefKey) ?? _equationCanonical;
        set => _store.SetPreference(DraftPrefKey, value ?? "");
    }

    /// <summary>Lab-local preferences (e.g. the Lab's wheel speed), stored
    /// in the Lab store only — never the main store's preference table.</summary>
    public string? GetPreference(string key) => _store.GetPreference(key);

    public void SetPreference(string key, string value) => _store.SetPreference(key, value);

    private static FractalCamera DefaultCamera() =>
        FractalCamera.FromStrings(DefaultCenterX, DefaultCenterY, DefaultSpan);

    private static LabProgram CompileOrDefault(string text, out string canonical)
    {
        var parsed = EquationParser.Parse(text);
        if (parsed.Success && parsed.Root is not null &&
            LabCompiler.TryCompile(parsed.Root, parsed.CanonicalText!, out var program, out _) &&
            program is not null)
        {
            canonical = program.CanonicalText;
            return program;
        }
        var fallback = EquationParser.Parse(DefaultEquation);
        LabCompiler.TryCompile(fallback.Root!, fallback.CanonicalText!, out var def, out _);
        canonical = def!.CanonicalText;
        return def;
    }

    public SceneSnapshot CurrentScene() => new(
        _camera.CenterXString, _camera.CenterYString, _camera.SpanString,
        CameraMath.ZoomForSpanString(_camera.SpanString),
        LabFractalId, _paletteId, "auto", 1);

    /// <summary>
    /// The Apply button. Parses and validates the typed equation; on success
    /// the Lab switches to it at the default framing with a fresh history.
    /// On ANY failure the last-good equation, camera, and history are
    /// untouched — only the draft is remembered.
    /// </summary>
    public LabApplyResult TryApply(string? text)
    {
        DraftText = text ?? "";
        var parsed = EquationParser.Parse(text);
        if (!parsed.Success || parsed.Root is null)
            return new LabApplyResult(false,
                parsed.Error ?? "That equation didn't work.", parsed.ErrorPosition);
        if (!LabCompiler.TryCompile(parsed.Root, parsed.CanonicalText!, out var program, out var error) ||
            program is null)
            return new LabApplyResult(false,
                error ?? "That equation is too complicated — try a simpler one.", -1);

        _program = program;
        _equationCanonical = program.CanonicalText;
        _store.SetPreference(EquationPrefKey, _equationCanonical);
        _camera = DefaultCamera();
        _store.ClearHistory();
        _store.CommitHistoryEntry(CurrentScene(), "equation", null);
        return new LabApplyResult(true, null, -1);
    }

    /// <summary>Clamp a span into the Lab's allowed range [1e-6, 100].</summary>
    public static BigFloat ClampSpan(BigFloat span)
    {
        var min = BigFloat.Parse(MinSpan, span.Precision);
        var max = BigFloat.Parse(MaxSpan, span.Precision);
        if (span.CompareTo(min) < 0) return min;
        if (span.CompareTo(max) > 0) return max;
        return span;
    }

    /// <summary>True when a span string is inside the Lab's allowed range.</summary>
    public static bool SpanAllowed(string spanText)
    {
        var span = BigFloat.Parse(spanText, 128);
        return span.CompareTo(BigFloat.Parse(MinSpan, 128)) >= 0
            && span.CompareTo(BigFloat.Parse(MaxSpan, 128)) <= 0;
    }

    /// <summary>Session-pointer checkpoint during a gesture (no history entry).</summary>
    public void Checkpoint() => _store.SaveScene(CurrentScene());

    /// <summary>
    /// Commit at gesture end: session save plus a history entry when the
    /// view actually moved (mirrors the main explorer's EndGesture).
    /// </summary>
    public void CommitGesture(string kind)
    {
        var scene = CurrentScene();
        _store.SaveScene(scene);
        var head = _store.LoadCurrentHistoryScene();
        if (head is null || !ScenesEqual(head, scene))
        {
            _store.CommitHistoryEntry(scene, kind, null);
            _store.PruneHistory(200);
            _store.PruneOrphanSnapshots();
        }
    }

    /// <summary>Reset View for the Lab: back to the equation's default framing.</summary>
    public void ResetView()
    {
        _camera = DefaultCamera();
        CommitGesture("reset");
    }

    public SceneSnapshot? Undo()
    {
        var scene = _store.Undo();
        if (scene is not null) ApplyStoredScene(scene);
        return scene;
    }

    public SceneSnapshot? Redo()
    {
        var scene = _store.Redo();
        if (scene is not null) ApplyStoredScene(scene);
        return scene;
    }

    public SceneSnapshot? JumpToHistory(long entryId)
    {
        var scene = _store.JumpToHistory(entryId);
        if (scene is not null) ApplyStoredScene(scene);
        return scene;
    }

    private void ApplyStoredScene(SceneSnapshot scene)
    {
        _camera = FractalCamera.FromScene(scene);
        _paletteId = scene.PaletteId;
    }

    public IReadOnlyList<HistoryEntry> GetHistory() => _store.GetHistory();
    public long? CurrentHistoryEntryId => _store.CurrentHistoryEntryId;
    public int HistoryCount => _store.HistoryCount;

    private static bool ScenesEqual(SceneSnapshot a, SceneSnapshot b) =>
        a.CenterX == b.CenterX && a.CenterY == b.CenterY
        && a.HorizontalSpan == b.HorizontalSpan && a.PaletteId == b.PaletteId
        && a.FractalId == b.FractalId;

    public void Dispose() => _store.Dispose();
}
