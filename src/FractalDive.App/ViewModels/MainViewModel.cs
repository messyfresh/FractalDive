using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FractalDive.App.Updates;
using FractalDive.Core;
using Velopack;

namespace FractalDive.App.ViewModels;

/// <summary>
/// The explorer brain: camera (Round 4: FractalCamera — BigFloat + canonical
/// decimal strings, exact to span ~1e-100; no double ever holds an absolute
/// coordinate), wheel-zoom animation in the log domain, progressive
/// preview→final rendering with generation-tagged stale-frame discard,
/// transform-the-last-frame feedback during motion, fractal-family
/// switching, and the full never-lose-your-place state integration
/// (checkpoints every 300 ms during movement, commit at gesture end,
/// restore on launch).
/// </summary>
public partial class MainViewModel : ViewModelBase, IDisposable
{
    private const string InteriorColorPrefKey = "interior_color";

    private readonly SceneStore _store;
    private readonly bool _designMode;
    private ComputeSharpRenderer? _rendererCache;
    private ComputeSharpRenderer Renderer => _rendererCache ??= new ComputeSharpRenderer();

    // Movie maker (Round 5): its own renderer instance so the job never
    // contends with the interactive view.
    private ComputeSharpRenderer? _movieRendererCache;
    private ComputeSharpRenderer MovieRenderer => _movieRendererCache ??= new ComputeSharpRenderer();
    private CancellationTokenSource? _movieCts, _estimateCts;
    private int _estimateGeneration;
    private (BigFloat X, BigFloat Y)? _movieTargetPoint;
    private double _movieDoublingsPerSecond = 1.0;
    private string _movieSpeedLabel = "Zoomy";
    private MovieEstimate? _currentEstimate;
    private string? _lastMoviePath;

    // Camera (FractalCamera: BigFloat values + canonical strings).
    private FractalCamera _camera = FractalCamera.FromStrings("-0.5", "0", "3.5");
    private string _familyId = Fractals.MandelbrotId;
    private string _paletteId = Palettes.Rainbow.Id;

    // Viewport in render pixels.
    private int _viewW = 960, _viewH = 540;
    private (int W, int H)? _pendingSize;

    // Rendering pipeline.
    private int _generation;
    private CancellationTokenSource? _renderCts;
    // Round 8: render coalescing (see RequestRender). While a render is
    // in flight, further requests only set _renderPending; the in-flight
    // frame stays current-generation and is presented when it lands.
    private bool _renderBusy;
    private bool _renderPending;
    private RenderResult? _lastResult;
    private SceneSnapshot? _lastResultScene;
    private (string X, string Y, string Span) _displayedCamera = ("-0.5", "0", "3.5");
    private bool _hasFrame;
    private long _thumbEntryId = -1;
    private string _thumbSceneKey = "";

    // Gestures / animation.
    private bool _gestureActive;
    private string _gestureKind = "zoom";
    private FractalCamera _panStart = FractalCamera.FromStrings("-0.5", "0", "3.5");
    private double _panStartPx, _panStartPy;
    private bool _animating;
    private BigFloat _targetSpan = BigFloat.Parse("3.5", 256);
    private BigFloat _anchorX = BigFloat.Zero(256), _anchorY = BigFloat.Zero(256);
    private double _anchorPx, _anchorPy;
    private DateTime _lastPreviewRequestUtc = DateTime.MinValue;
    private DateTime _lastTickUtc = DateTime.MinValue;
    private bool _cameraDirty;
    private bool _prefsDirty;
    private double _wheelFactor = 2.0;

    private readonly DispatcherTimer _animTimer;
    private readonly DispatcherTimer _checkpointTimer;
    private readonly DispatcherTimer _sizeTimer;
    private readonly DispatcherTimer _softCommitTimer;
    private readonly DispatcherTimer _backupTimer;

    private bool _initializing = true;
    private SavedSpot? _pendingDeleteSpot;

    private readonly UpdateService _updateService = new();
    private UpdateInfo? _pendingUpdate;
    public string VersionText => $"Version {AppVersion.Current}";
    [ObservableProperty] private string _updateStatusText = "";
    [ObservableProperty] private bool _isUpdateAvailable;
    [ObservableProperty] private string _updateFoundText = "";
    [ObservableProperty] private bool _isCheckingForUpdates;

    /// <summary>Raised when a new frame's pixels are in CurrentBitmap (same instance): the view should invalidate the image.</summary>
    public event Action? FrameUpdated;
    /// <summary>Raised with the matrix that maps the displayed frame onto the current camera.</summary>
    public event Action<Matrix>? TransformChanged;

    [ObservableProperty] private WriteableBitmap? _currentBitmap;
    [ObservableProperty] private string _statusText = "Ready";
    [ObservableProperty] private string _zoomText = "";
    [ObservableProperty] private string _spanText = "";
    [ObservableProperty] private string _iterationsText = "";
    [ObservableProperty] private string _currentFamilyId = Fractals.MandelbrotId;
    [ObservableProperty] private bool _isRendering;
    [ObservableProperty] private double _wheelSpeedPercent = 50;
    [ObservableProperty] private PaletteDef _selectedPalette = Palettes.Rainbow;
    [ObservableProperty] private string _interiorColorId = InteriorColors.BlackId;
    public string InteriorBlackLabel => InteriorColorId == InteriorColors.BlackId ? "✓ Black" : "Black";
    public string InteriorWhiteLabel => InteriorColorId == InteriorColors.WhiteId ? "✓ White" : "White";
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private bool _isSpotsOpen;
    [ObservableProperty] private bool _isSaveSpotOpen;
    [ObservableProperty] private string _saveSpotName = "";
    [ObservableProperty] private bool _isDeleteConfirmOpen;
    [ObservableProperty] private bool _isMovieOpen;
    [ObservableProperty] private bool _isLabOpen;
    [ObservableProperty] private LabViewModel? _lab;
    [ObservableProperty] private bool _isPickingMovieTarget;
    [ObservableProperty] private bool _movieTargetChosen;
    [ObservableProperty] private bool _moviePolicyCenter;
    [ObservableProperty] private bool _movieUseFasterQuality;
    [ObservableProperty] private bool _isMovieRunning;
    [ObservableProperty] private bool _isMovieReady;
    [ObservableProperty] private string _moviePickHint = "";
    [ObservableProperty] private string _movieSummaryText = "";
    [ObservableProperty] private string _movieEstimateText = "";
    [ObservableProperty] private string _movieLongWarning = "";
    [ObservableProperty] private string _movieProgressText = "";
    [ObservableProperty] private string _movieReadyText = "";
    [ObservableProperty] private int _movieLengthSeconds = 5;
    [ObservableProperty] private int _movieFramesDone = 0;
    [ObservableProperty] private int _movieTotalFrames = 0;

    public bool IsMovieSetup => IsMovieOpen && !IsMovieRunning && !IsMovieReady;
    public bool CanMakeMovie => MovieTargetChosen && !IsMovieRunning;

    public ObservableCollection<PaletteItem> PaletteList { get; } = [];
    public ObservableCollection<FamilyItem> FamilyList { get; } = [];
    public ObservableCollection<ThumbItem> Filmstrip { get; } = [];
    public ObservableCollection<ThumbItem> Spots { get; } = [];

    public MainViewModel()
    {
        _designMode = Design.IsDesignMode;
        UpdateStatusText = _updateService.IsInstalled
            ? "Updates: not checked yet. Happy diving!"
            : "Updates: install FractalDive to get updates.";
        foreach (var def in Palettes.All)
            PaletteList.Add(new PaletteItem(def, SelectPalette));
        foreach (var def in Fractals.All)
            FamilyList.Add(new FamilyItem(def, SwitchFamily));

        _store = _designMode
            ? new SceneStore(Path.Combine(Path.GetTempPath(), "fractaldivetests", "design.db"))
            : StatePaths.OpenDefault();

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _animTimer.Tick += (_, _) => AnimationTick();
        _checkpointTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _checkpointTimer.Tick += (_, _) => CheckpointTick();
        _sizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _sizeTimer.Tick += (_, _) => ApplyPendingSize();
        _softCommitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _softCommitTimer.Tick += (_, _) => { _softCommitTimer.Stop(); if (_gestureActive) EndGesture(); };
        _backupTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _backupTimer.Tick += (_, _) => _ = Task.Run(SaveBackup);

        if (!_designMode)
        {
            // Restore the exact last scene ("welcome back").
            var scene = _store.LoadCurrent();
            if (scene is not null) SetCameraFromScene(scene);
            _paletteId = scene?.PaletteId ?? _paletteId;
            _selectedPalette = Palettes.Get(_paletteId);

            if (double.TryParse(_store.GetPreference("wheel_factor_per_notch"),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out double factor)
                && factor is >= 1.2 and <= 4.0)
            {
                _wheelFactor = factor;
                _wheelSpeedPercent = FactorToPercent(factor);
            }
            _interiorColorId = InteriorColors.Normalize(_store.GetPreference(InteriorColorPrefKey));

            if (_store.HistoryCount == 0)
                _store.CommitHistoryEntry(CurrentSceneSnapshot(), "home", null);

            SyncFamilySelection();
            RefreshFilmstrip();
            RefreshSpots();
            RefreshNavState();
            UpdateStatus();
            _checkpointTimer.Start();
            _backupTimer.Start();
        }
        _initializing = false;

        // Headless verification hook: open the app with the Equation Lab
        // visible (driven via Program.StartupArgs like the CLI hooks).
        if (Program.StartupArgs.Contains("--open-lab"))
            EnterLab();
    }

    // ---------------- scene helpers ----------------

    private SceneSnapshot CurrentSceneSnapshot() => new(
        _camera.CenterXString, _camera.CenterYString, _camera.SpanString,
        _camera.ZoomRatio(), _familyId, _paletteId, "auto", 1);

    private void SetCameraFromScene(SceneSnapshot scene)
    {
        _camera = FractalCamera.FromScene(scene);
        _familyId = Fractals.Get(scene.FractalId).Id;
        _paletteId = scene.PaletteId;
        SelectedPalette = Palettes.Get(_paletteId);
        SyncFamilySelection();
    }

    private static bool ScenesEqual(SceneSnapshot a, SceneSnapshot b) =>
        a.CenterX == b.CenterX && a.CenterY == b.CenterY
        && a.HorizontalSpan == b.HorizontalSpan && a.PaletteId == b.PaletteId
        && a.FractalId == b.FractalId;

    private static string FormatZoom(double z)
    {
        // Cameron-readable: thousands separators while that is legible
        // ("×1,000,000"), scientific notation once it is not.
        if (z < 1e16) return "×" + z.ToString("N0", CultureInfo.InvariantCulture);
        int exp = (int)Math.Floor(Math.Log10(z));
        double m = z / Math.Pow(10, exp);
        return $"×{m:0.00}e{exp}";
    }

    private static string FormatSpan(string span)
    {
        // Short strings read best verbatim ("3.5", "0.0000035", "3.5e-20");
        // long canonical strings collapse to compact scientific form.
        if (span.Length <= 10) return span;
        double log10 = BigFloat.Parse(span, 64).Log2Approx() * Math.Log10(2.0);
        int exp = (int)Math.Floor(log10);
        double mantissa = Math.Pow(10.0, log10 - exp);
        if (mantissa >= 9.9995) { mantissa /= 10.0; exp++; }
        return $"{mantissa:0.00}e{exp}";
    }

    private void UpdateStatus()
    {
        double zoom = _camera.ZoomRatio();
        ZoomText = "Zoom " + FormatZoom(zoom);
        SpanText = "Span " + FormatSpan(_camera.SpanString);
        IterationsText = $"Iterations {IterationPolicy.CapForZoom(zoom)}";
        StatusText = IsRendering
            ? "Drawing…"
            : _lastResult is not null ? $"Ready · {_lastResult.Stats.Tier}" : "Ready";
    }

    // ---------------- families ----------------

    private void SwitchFamily(FamilyItem item) => SwitchFamily(item.Def.Id);

    public void SwitchFamily(string familyId)
    {
        var def = Fractals.Get(familyId);
        if (def.Id == _familyId) return;
        StopAnimation(commit: false);
        _gestureActive = false;
        _familyId = def.Id;
        _camera = FractalCamera.FromStrings(def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan, def.FlipY);
        SyncFamilySelection();
        BeginGesture("family");
        EndGesture();
    }

    private void SyncFamilySelection()
    {
        CurrentFamilyId = _familyId;
        foreach (var item in FamilyList)
            item.IsCurrent = item.Def.Id == _familyId;
    }

    // ---------------- viewport ----------------

    public void SetViewportSize(double widthPx, double heightPx)
    {
        int w = (int)Math.Round(widthPx), h = (int)Math.Round(heightPx);
        if (w < 160 || h < 90) return;
        // Cap the render size (uniform scale) so huge windows stay responsive.
        double s = Math.Min(1.0, Math.Min(2560.0 / w, 1440.0 / h));
        w = Math.Max(160, (int)(w * s));
        h = Math.Max(90, (int)(h * s));
        if (Math.Abs(w - _viewW) <= 2 && Math.Abs(h - _viewH) <= 2 && _hasFrame) return;
        _pendingSize = (w, h);
        _sizeTimer.Stop();
        _sizeTimer.Start();
    }

    private void ApplyPendingSize()
    {
        _sizeTimer.Stop();
        if (_pendingSize is not { } p) return;
        _pendingSize = null;
        _viewW = p.W;
        _viewH = p.H;
        RequestRender();
    }

    // ---------------- rendering ----------------

    public void RequestRender()
    {
        if (_designMode) return;
        // Round 8 (deep-zoom black fix): coalesce, don't cancel-and-
        // discard. The old code incremented the generation and cancelled
        // the in-flight render on EVERY request. During a continuous
        // deep zoom the preview tier (rescaled-FP32 perturbation plus a
        // high-precision reference orbit) can take longer than the
        // 150 ms preview throttle, so each preview was cancelled — or
        // finished just after the next request and was discarded as
        // stale — and no fresh deep frame EVER landed. The canvas kept
        // stretching the last shallow frame; zoomed far enough, its
        // anchor region reads as flat black. Now a request that arrives
        // while a render is busy only marks a pending re-render: the
        // in-flight frame stays current-generation and IS presented
        // (transformed onto the live camera), and when it finishes, the
        // pending request starts a fresh render for the then-current
        // camera. Latest-wins is preserved — a completed frame is only
        // ever shown through the transform onto the current camera, so
        // the view never snaps backward.
        if (_renderBusy)
        {
            _renderPending = true;
            return;
        }
        _renderBusy = true;
        int gen = Interlocked.Increment(ref _generation);
        _renderCts?.Cancel();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        var scene = CurrentSceneSnapshot();
        string palette = _paletteId;
        var interiorColorId = _interiorColorId;
        int cap = IterationPolicy.CapForZoom(_camera.ZoomRatio());
        int w = _viewW, h = _viewH;
        // While a gesture/animation is running, render previews only.
        // A final for a mid-gesture camera is superseded by definition,
        // and at deep spans it can hold the renderer's GPU lock for
        // seconds-to-minutes against the previews that keep the view
        // alive. The final is requested when the gesture ends (the
        // gesture flags are cleared before that request).
        bool previewOnly = _animating || _gestureActive;
        IsRendering = true;
        UpdateStatus();
        _ = Task.Run(async () =>
        {
            try
            {
                if (w > 640 || h > 360)
                {
                    int pw = Math.Max(160, w / 3), ph = Math.Max(90, h / 3);
                    // Round 10 (smart previews, docs/diagnosis/round9-deep-black.md):
                    // the preview cap scales with the final cap and auto-deepens
                    // when the preview comes back saturated, replacing the flat
                    // 400 cap that painted slow-escape halos pure black. Only the
                    // terminal preview is presented; the Round 8 transform keeps
                    // the previous frame up while it renders.
                    var smart = await SmartPreview.RenderAsync(Renderer,
                        RenderRequest.FromScene(scene, pw, ph, cap, RenderQuality.Preview), cap, cts.Token);
                    var preview = smart.Result;
                    var pbgra = Palettes.ColorizeToArray(preview.Counts, preview.Smooth, smart.CapUsed, palette, interiorColorId);
                    Dispatcher.UIThread.Post(() => ApplyFrame(gen, preview, pbgra, scene, isFinal: false));
                }
                if (!previewOnly)
                {
                    var final = await Renderer.RenderAsync(
                        RenderRequest.FromScene(scene, w, h, cap, RenderQuality.Final), cts.Token);
                    var fbgra = Palettes.ColorizeToArray(final.Counts, final.Smooth, cap, palette, interiorColorId);
                    Dispatcher.UIThread.Post(() => ApplyFrame(gen, final, fbgra, scene, isFinal: true));
                }
            }
            catch (OperationCanceledException) { /* superseded */ }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (gen != _generation) return;
                    IsRendering = false;
                    StatusText = "Render problem: " + ex.Message;
                });
            }
            finally
            {
                Dispatcher.UIThread.Post(() => OnRenderTaskFinished(gen));
            }
        });
    }

    private void OnRenderTaskFinished(int gen)
    {
        _renderBusy = false;
        if (gen == _generation && !_animating && !_gestureActive)
            IsRendering = false;
        if (_renderPending)
        {
            _renderPending = false;
            RequestRender();
        }
        UpdateStatus();
    }

    private void ApplyFrame(int gen, RenderResult result, byte[] bgra, SceneSnapshot scene, bool isFinal)
    {
        if (gen != _generation) return; // stale frame: discard
        // Round 8 (zoom-start flicker fix): when the frame size changes
        // (settled full-size final -> first 1/3-size preview of a
        // gesture, and back at gesture end), the replacement bitmap
        // must be fully written BEFORE it becomes CurrentBitmap. The
        // old code assigned the new WriteableBitmap first — a fresh
        // WriteableBitmap is zero-filled, i.e. black — and copied the
        // pixels in afterwards; Avalonia's compositor thread can
        // present the assigned bitmap in between, producing one or a
        // few black frames exactly when a zoom starts. Fill first,
        // swap second. (Same-size frames keep the write-in-place path.)
        var bitmap = CurrentBitmap;
        if (bitmap is null
            || bitmap.PixelSize.Width != result.Width
            || bitmap.PixelSize.Height != result.Height)
        {
            bitmap = new WriteableBitmap(
                new PixelSize(result.Width, result.Height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul);
        }
        using (var fb = bitmap.Lock())
        {
            int rowBytes = result.Width * 4;
            for (int y = 0; y < result.Height; y++)
                Marshal.Copy(bgra, y * rowBytes,
                    fb.Address + y * fb.RowBytes, rowBytes);
        }
        if (!ReferenceEquals(bitmap, CurrentBitmap))
            CurrentBitmap = bitmap;
        _lastResult = result;
        _lastResultScene = scene;
        _displayedCamera = (scene.CenterX, scene.CenterY, scene.HorizontalSpan);
        _hasFrame = true;
        FrameUpdated?.Invoke();
        UpdateTransform();
        if (isFinal)
        {
            IsRendering = false;
            UpdateStatus();
            MaybeUpdateEntryThumbnail(scene);
        }
    }

    private void UpdateTransform()
    {
        if (!_hasFrame) return;
        var (scale, tx, ty) = FrameTransform.Compute(
            _displayedCamera.X, _displayedCamera.Y, _displayedCamera.Span,
            _camera.CenterXString, _camera.CenterYString, _camera.SpanString,
            _viewW, _viewH);
        TransformChanged?.Invoke(new Matrix(scale, 0, 0, scale, tx, ty));
    }

    private void MaybeUpdateEntryThumbnail(SceneSnapshot scene)
    {
        long? entryId = _store.CurrentHistoryEntryId;
        if (entryId is null) return;
        string key = string.Join("|", scene.CenterX, scene.CenterY, scene.HorizontalSpan, scene.PaletteId);
        if (entryId.Value == _thumbEntryId && key == _thumbSceneKey) return;
        var head = _store.LoadCurrentHistoryScene();
        if (head is null || !ScenesEqual(head, scene)) return; // frame isn't the head scene
        byte[]? thumb = MakeThumbnail();
        if (thumb is null) return;
        _thumbEntryId = entryId.Value;
        _thumbSceneKey = key;
        _store.UpdateCurrentEntryThumbnail(thumb);
        RefreshFilmstrip();
    }

    /// <summary>Downscale the last colorized frame to a PNG thumbnail (192 px wide).</summary>
    private byte[]? MakeThumbnail()
    {
        if (_lastResult is null) return null;
        var bgra = Palettes.ColorizeToArray(
            _lastResult.Counts, _lastResult.Smooth, _lastResult.Stats.IterationCap, _paletteId, _interiorColorId);
        int sw = _lastResult.Width, sh = _lastResult.Height;
        int tw = 192, th = Math.Max(1, (int)Math.Round(192.0 * sh / sw));
        var small = new byte[tw * th * 4];
        for (int y = 0; y < th; y++)
        {
            int sy = Math.Min(sh - 1, (int)((y + 0.5) * sh / th));
            for (int x = 0; x < tw; x++)
            {
                int sx = Math.Min(sw - 1, (int)((x + 0.5) * sw / tw));
                Array.Copy(bgra, (sy * sw + sx) * 4, small, (y * tw + x) * 4, 4);
            }
        }
        return PngWriter.EncodeBgra(tw, th, small);
    }

    // ---------------- gestures ----------------

    private void BeginGesture(string kind)
    {
        if (_gestureActive) return;
        _gestureActive = true;
        _gestureKind = kind;
    }

    private void EndGesture()
    {
        if (!_gestureActive) return;
        _gestureActive = false;
        _softCommitTimer.Stop();
        // Instant session commit at gesture end, then a history entry if
        // the view actually moved relative to the current entry.
        var scene = CurrentSceneSnapshot();
        _store.SaveScene(scene);
        var head = _store.LoadCurrentHistoryScene();
        if (head is null || !ScenesEqual(head, scene))
        {
            _store.CommitHistoryEntry(scene, _gestureKind, MakeThumbnail());
            _store.PruneHistory(200);
            _store.PruneOrphanSnapshots();
            _thumbEntryId = _store.CurrentHistoryEntryId ?? -1;
            _thumbSceneKey = string.Join("|", scene.CenterX, scene.CenterY, scene.HorizontalSpan, scene.PaletteId);
        }
        _cameraDirty = false;
        RefreshFilmstrip();
        RefreshNavState();
        UpdateStatus();
        RequestRender();
    }

    public void BeginPan(double px, double py)
    {
        StopAnimation(commit: false);
        BeginGesture("pan");
        _panStart = _camera.Clone();
        _panStartPx = px;
        _panStartPy = py;
    }

    public void PanTo(double px, double py)
    {
        if (!_gestureActive) return;
        _camera.CopyFrom(_panStart);
        _camera.PanByPixels(px - _panStartPx, py - _panStartPy, _viewW);
        _cameraDirty = true;
        UpdateTransform();
        UpdateStatus();
        ThrottledPreview();
    }

    public void EndPan() => EndGesture();

    public void OnWheel(double px, double py, double deltaY)
    {
        if (deltaY == 0) return;
        if (!_animating)
        {
            BeginGesture("zoom");
            _animating = true;
            _targetSpan = _camera.Span;
            _animTimer.Start();
        }
        var (ax, ay) = _camera.PixelToComplex(px, py, _viewW, _viewH);
        _anchorX = ax;
        _anchorY = ay;
        _anchorPx = px;
        _anchorPy = py;
        var newTarget = _targetSpan * BigFloat.FromDouble(
            Math.Pow(_wheelFactor, -deltaY), _targetSpan.Precision);
        // Bounded queue: never let pending motion exceed 24 doublings.
        double pending = Math.Abs(newTarget.Log2Approx() - _camera.Log2Span());
        if (pending <= 24) _targetSpan = ClampSpan(newTarget);
    }

    public void DoubleTapZoom(double px, double py) => StartAnchoredZoom(px, py, 2.5);

    public void RightClickZoomOut(double px, double py) => StartAnchoredZoom(px, py, 1.0 / 2.5);

    private void StartAnchoredZoom(double px, double py, double factor)
    {
        if (!_animating)
        {
            BeginGesture("zoom");
            _animating = true;
            _targetSpan = _camera.Span;
            _animTimer.Start();
        }
        var (ax, ay) = _camera.PixelToComplex(px, py, _viewW, _viewH);
        _anchorX = ax;
        _anchorY = ay;
        _anchorPx = px;
        _anchorPy = py;
        _targetSpan = ClampSpan(_targetSpan
            / BigFloat.FromDouble(factor, _targetSpan.Precision));
    }

    private void AnimationTick()
    {
        double logCur = _camera.Log2Span();
        double logTgt = _targetSpan.Log2Approx();
        double diff = logTgt - logCur;
        if (Math.Abs(diff) < 0.002)
        {
            ApplyAnchor(_targetSpan);
            _animating = false;
            _animTimer.Stop();
            _lastTickUtc = DateTime.MinValue;
            _cameraDirty = true;
            UpdateTransform();
            UpdateStatus();
            EndGesture();
            return;
        }
        // Clock-driven exponential approach in the log domain (Round 8):
        // the step fraction derives from elapsed wall time (tau ~ 65 ms,
        // i.e. ~0.22 per 16.7 ms tick), so DispatcherTimer coalescing
        // under render/bitmap load stretches the glide instead of making
        // it judder the way a fixed per-tick fraction did.
        var now = DateTime.UtcNow;
        double dtMs = _lastTickUtc == DateTime.MinValue
            ? 16.7
            : Math.Clamp((now - _lastTickUtc).TotalMilliseconds, 1.0, 100.0);
        _lastTickUtc = now;
        double step = diff * (1.0 - Math.Exp(-dtMs / 65.0));
        ApplyAnchor(_camera.SpanFromLog2(logCur + step));
        _cameraDirty = true;
        UpdateTransform();
        UpdateStatus();
        ThrottledPreview();
    }

    private void ApplyAnchor(BigFloat newSpan)
    {
        // Keep the anchor's complex point fixed under its pixel.
        _camera.ZoomKeepingAnchor(_anchorX, _anchorY, _anchorPx, _anchorPy,
            _viewW, _viewH, newSpan);
    }

    private void StopAnimation(bool commit)
    {
        if (!_animating) return;
        _animating = false;
        _animTimer.Stop();
        _lastTickUtc = DateTime.MinValue;
        if (commit) EndGesture();
    }

    private void ThrottledPreview()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastPreviewRequestUtc).TotalMilliseconds < 150) return;
        _lastPreviewRequestUtc = now;
        RequestRender();
    }

    private BigFloat ClampSpan(BigFloat span)
    {
        // The camera floor is per-family (Fractals registry): each family's
        // renderer is validated only down to its MinSpan. Ceiling unchanged
        // from Round 3.
        var min = BigFloat.Parse(Fractals.Get(_familyId).MinSpan, span.Precision);
        var max = BigFloat.FromInt(100, span.Precision);
        if (span.CompareTo(min) < 0) return min;
        if (span.CompareTo(max) > 0) return max;
        return span;
    }

    private void CheckpointTick()
    {
        if (_cameraDirty)
        {
            _cameraDirty = false;
            var scene = CurrentSceneSnapshot();
            _ = Task.Run(() => _store.SaveScene(scene));
        }
        if (_prefsDirty)
        {
            _prefsDirty = false;
            string value = _wheelFactor.ToString(CultureInfo.InvariantCulture);
            _ = Task.Run(() => _store.SetPreference("wheel_factor_per_notch", value));
        }
    }

    // ---------------- commands ----------------

    [RelayCommand]
    private void Stop()
    {
        // Discard pending motion at the currently visible view.
        if (_animating)
        {
            _targetSpan = _camera.Span;
            _animating = false;
            _animTimer.Stop();
        }
        _renderCts?.Cancel();
        if (_gestureActive) EndGesture();
        else RequestRender();
    }

    [RelayCommand]
    private void ZoomIn() => StartAnchoredZoom(_viewW / 2.0, _viewH / 2.0, 2.0);

    [RelayCommand]
    private void ZoomOut() => StartAnchoredZoom(_viewW / 2.0, _viewH / 2.0, 0.5);

    [RelayCommand]
    private void ResetView() => NavigateHome("reset");

    [RelayCommand]
    private void Home() => NavigateHome("home");

    private void NavigateHome(string kind)
    {
        StopAnimation(commit: false);
        _gestureActive = false;
        // Home / Reset View go to the CURRENT family's default view
        // (Round 3 had only Mandelbrot; the target follows the family).
        var def = Fractals.Get(_familyId);
        _camera = FractalCamera.FromStrings(def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan, def.FlipY);
        BeginGesture(kind);
        EndGesture();
    }

    private void FinalizePendingGesture()
    {
        StopAnimation(commit: false);
        if (_gestureActive) EndGesture();
        // If the session scene (e.g. restored after a crash mid-gesture)
        // is ahead of the head history entry, commit it so Undo/Redo can
        // return here.
        var head = _store.LoadCurrentHistoryScene();
        var cur = CurrentSceneSnapshot();
        if (head is not null && !ScenesEqual(head, cur))
            _store.CommitHistoryEntry(cur, "restore", MakeThumbnail());
    }

    [RelayCommand]
    private void Undo()
    {
        FinalizePendingGesture();
        var scene = _store.Undo();
        if (scene is not null) ApplyScene(scene);
        RefreshFilmstrip();
        RefreshNavState();
    }

    [RelayCommand]
    private void Redo()
    {
        FinalizePendingGesture();
        var scene = _store.Redo();
        if (scene is not null) ApplyScene(scene);
        RefreshFilmstrip();
        RefreshNavState();
    }

    private void ApplyScene(SceneSnapshot scene)
    {
        SetCameraFromScene(scene);
        _cameraDirty = false;
        UpdateStatus();
        RequestRender();
    }

    private void JumpToEntry(ThumbItem item)
    {
        if (item.Id == _store.CurrentHistoryEntryId) return;
        FinalizePendingGesture();
        var scene = _store.JumpToHistory(item.Id);
        if (scene is not null) ApplyScene(scene);
        RefreshFilmstrip();
        RefreshNavState();
    }

    // ---------------- spots ----------------

    [RelayCommand]
    private void SaveSpot()
    {
        SaveSpotName = $"Spot {Spots.Count + 1}";
        IsSaveSpotOpen = true;
    }

    [RelayCommand]
    private void ConfirmSaveSpot()
    {
        string name = string.IsNullOrWhiteSpace(SaveSpotName) ? "Spot" : SaveSpotName.Trim();
        _store.SaveSpot(name, CurrentSceneSnapshot(), MakeThumbnail());
        IsSaveSpotOpen = false;
        RefreshSpots();
    }

    [RelayCommand]
    private void CancelSaveSpot() => IsSaveSpotOpen = false;

    [RelayCommand]
    private void ToggleSpots()
    {
        IsSpotsOpen = !IsSpotsOpen;
        if (IsSpotsOpen) RefreshSpots();
    }

    private void GoToSpot(ThumbItem item)
    {
        StopAnimation(commit: false);
        _gestureActive = false;
        SetCameraFromScene(item.Scene);
        IsSpotsOpen = false;
        BeginGesture("spot");
        EndGesture();
    }

    private void AskDeleteSpot(ThumbItem item)
    {
        _pendingDeleteSpot = _store.ListSpots().FirstOrDefault(s => s.Id == item.Id);
        IsDeleteConfirmOpen = true;
    }

    [RelayCommand]
    private void ConfirmDeleteSpot()
    {
        // The app's only confirmation: deleting a saved spot is the one
        // action Undo cannot reverse.
        if (_pendingDeleteSpot is not null)
        {
            _store.DeleteSpot(_pendingDeleteSpot.Id);
            _pendingDeleteSpot = null;
            RefreshSpots();
        }
        IsDeleteConfirmOpen = false;
    }

    [RelayCommand]
    private void CancelDeleteSpot()
    {
        _pendingDeleteSpot = null;
        IsDeleteConfirmOpen = false;
    }

    // ---------------- equation lab ----------------

    [RelayCommand]
    private void EnterLab()
    {
        FinalizePendingGesture();
        _store.SaveScene(CurrentSceneSnapshot());
        StopAnimation(commit: false);
        // Cancel any in-flight explorer render: the Lab has its own renderer.
        Interlocked.Increment(ref _generation);
        _renderCts?.Cancel();
        _renderPending = false; // the Lab owns rendering until ExitLab
        Lab ??= new LabViewModel(_wheelFactor, ExitLab);
        IsLabOpen = true;
    }

    /// <summary>The Lab's onExit target: hide the overlay and redraw the explorer where it was.</summary>
    public void ExitLab()
    {
        IsLabOpen = false;
        RequestRender();
    }

    public void LabUndo()
    {
        if (IsLabOpen) Lab?.UndoCommand.Execute(null);
    }

    public void LabRedo()
    {
        if (IsLabOpen) Lab?.RedoCommand.Execute(null);
    }

    // ---------------- updates ----------------

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingForUpdates) return;
        IsCheckingForUpdates = true;
        IsUpdateAvailable = false;
        try
        {
            if (!_updateService.IsInstalled)
            {
                UpdateStatusText = "Updates work in the installed app.";
                return;
            }
            UpdateStatusText = "Checking for updates...";
            var info = await _updateService.CheckAsync();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (info == null)
                {
                    UpdateStatusText = "You're up to date!";
                }
                else
                {
                    _pendingUpdate = info;
                    UpdateFoundText = $"Update found: v{info.TargetFullRelease.Version}";
                    UpdateStatusText = "A new version is ready to download.";
                    IsUpdateAvailable = true;
                }
            });
        }
        catch (Exception)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                UpdateStatusText = "Couldn't check for updates. Is the internet on?");
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsCheckingForUpdates = false);
        }
    }

    [RelayCommand]
    private async Task UpdateNowAsync()
    {
        if (_pendingUpdate == null) return;
        try
        {
            UpdateStatusText = "Downloading update... 0%";
            await _updateService.DownloadAsync(_pendingUpdate, p =>
                Dispatcher.UIThread.Post(() => UpdateStatusText = $"Downloading update... {p}%"));
            await Dispatcher.UIThread.InvokeAsync(() =>
                UpdateStatusText = "Installing update - FractalDive will restart...");
            _updateService.ApplyAndRestart(_pendingUpdate);
        }
        catch (Exception)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                UpdateStatusText = "The update didn't work. The old version is still here.");
        }
    }

    // ---------------- movie ----------------

    [DllImport("user32.dll")] private static extern bool MessageBeep(uint uType);

    partial void OnIsMovieOpenChanged(bool value) => OnPropertyChanged(nameof(IsMovieSetup));
    partial void OnIsMovieRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsMovieSetup));
        OnPropertyChanged(nameof(CanMakeMovie));
    }
    partial void OnIsMovieReadyChanged(bool value) => OnPropertyChanged(nameof(IsMovieSetup));
    partial void OnMovieTargetChosenChanged(bool value) => OnPropertyChanged(nameof(CanMakeMovie));
    partial void OnMoviePolicyCenterChanged(bool value) => RefreshMoviePlan();
    partial void OnMovieUseFasterQualityChanged(bool value) => RefreshMoviePlan();

    [RelayCommand]
    private void MakeMovie()
    {
        if (IsMovieRunning) { IsMovieOpen = true; return; }
        _movieTargetPoint = null;
        MovieTargetChosen = false;
        IsPickingMovieTarget = true;
        IsMovieReady = false;
        MovieEstimateText = "";
        MovieLongWarning = "";
        MovieSummaryText = "";
        MoviePickHint = "Click the fractal where the movie should zoom to";
        IsMovieOpen = true;
    }

    public bool TryMoviePick(double px, double py)
    {
        if (!IsMovieOpen || !IsPickingMovieTarget || IsMovieRunning || _designMode) return false;
        _movieTargetPoint = _camera.PixelToComplex(px, py, _viewW, _viewH);
        MovieTargetChosen = true;
        IsPickingMovieTarget = false;
        MoviePickHint = "Got it! The movie zooms to the spot you clicked.";
        RefreshMoviePlan();
        return true;
    }

    [RelayCommand]
    private void UseCurrentCenter()
    {
        _movieTargetPoint = (_camera.CenterX, _camera.CenterY);
        MovieTargetChosen = true;
        IsPickingMovieTarget = false;
        MoviePickHint = "The movie zooms into the middle of where you are looking.";
        RefreshMoviePlan();
    }

    [RelayCommand]
    private void SetMovieLength(string seconds)
    {
        int value = int.Parse(seconds);
        MovieLengthSeconds = value;
        RefreshMoviePlan();
    }

    [RelayCommand]
    private void SetMovieSpeed(string which)
    {
        _movieDoublingsPerSecond = which switch
        {
            "gentle" => 0.5,
            "zoomy" => 1.0,
            "fast" => 2.0,
            _ => 1.0,
        };
        _movieSpeedLabel = which switch
        {
            "gentle" => "Gentle",
            "zoomy" => "Zoomy",
            "fast" => "Super fast",
            _ => "Zoomy",
        };
        RefreshMoviePlan();
    }

    [RelayCommand]
    private async Task MakeMyMovie()
    {
        var plan = BuildMoviePlan();
        if (plan is null) return;
        IsMovieRunning = true;
        IsMovieReady = false;
        MovieTotalFrames = plan.FrameCount;
        MovieFramesDone = 0;
        MovieProgressText = "Starting your movie...";
        _movieCts = new CancellationTokenSource();
        var runner = new MovieJobRunner(MovieRenderer);
        var progress = new Progress<MovieProgress>(OnMovieProgress);
        MovieJobResult result;
        try
        {
            result = await runner.RunAsync(plan, MovieJobRunner.DefaultVideosDirectory,
                MovieUseFasterQuality ? RenderQuality.Preview : RenderQuality.Final,
                _currentEstimate, progress, _movieCts.Token,
                interiorColorId: InteriorColorId);
        }
        catch (Exception ex)
        {
            result = new MovieJobResult(false, false, null, "", "none", 0,
                TimeSpan.Zero, ex.Message, null);
        }
        IsMovieRunning = false;
        if (result.Success)
        {
            _lastMoviePath = result.FinalPath;
            IsMovieReady = true;
            MovieReadyText = "Your movie is ready! " + Path.GetFileName(result.FinalPath!);
            StatusText = "Your movie is ready!";
            MessageBeep(0x00000040); // MB_ICONASTERISK — the "ready" sound
        }
        else if (result.Cancelled)
        {
            StatusText = "Movie stopped — nothing was saved.";
            MovieProgressText = "";
        }
        else
        {
            StatusText = "Movie didn't work — " + (result.Error ?? "unknown problem");
        }
    }

    [RelayCommand]
    private void CancelMovie()
    {
        _movieCts?.Cancel();
        if (IsMovieRunning) MovieProgressText += " (stopping...)";
    }

    [RelayCommand]
    private void WatchMovie()
    {
        if (_lastMoviePath is not null && File.Exists(_lastMoviePath))
            Process.Start(new ProcessStartInfo(_lastMoviePath) { UseShellExecute = true });
    }

    [RelayCommand]
    private void CloseMoviePanel()
    {
        IsMovieOpen = false;
        IsPickingMovieTarget = false;
    }

    private MoviePlan? BuildMoviePlan()
    {
        if (_movieTargetPoint is not { } p) return null;
        var start = CurrentSceneSnapshot();
        int W = 1920, H = 1080;
        // P's pixel in the MOVIE frame, from its fraction of the start view:
        int prec = FractalCamera.PrecisionForSpan(BigFloat.Parse(start.HorizontalSpan, 256));
        var c0x = BigFloat.Parse(start.CenterX, prec); var c0y = BigFloat.Parse(start.CenterY, prec);
        var span = BigFloat.Parse(start.HorizontalSpan, prec);
        var spanYMovie = span * BigFloat.FromInt(H, prec) / BigFloat.FromInt(W, prec);
        double fx = ((p.X - c0x) / span).ToDouble();
        double fyUp = ((p.Y - c0y) / spanYMovie).ToDouble();
        double pixelX = Math.Clamp((fx + 0.5) * W - 0.5, 0, W - 1);
        double pixelY = Math.Clamp((0.5 - fyUp) * H - 0.5, 0, H - 1);
        // End span: zoom by 2^(rate * seconds), clamped at the family floor.
        var s1 = span * BigFloat.FromDouble(Math.Pow(2.0, -_movieDoublingsPerSecond * MovieLengthSeconds), prec);
        var minSpan = BigFloat.Parse(Fractals.Get(_familyId).MinSpan, prec);
        if (s1.CompareTo(minSpan) < 0) s1 = minSpan;
        string endSpan = FractalCamera.FromValues(c0x, c0y, s1).SpanString;
        var policy = MoviePolicyCenter ? MovieCameraPolicy.CenterTheClick
                                       : MovieCameraPolicy.KeepClickedPointAtScreenPosition;
        return MoviePlan.Create(start, p.X.ToCanonicalString(), p.Y.ToCanonicalString(),
            pixelX, pixelY, W, H, 30, MoviePlan.FrameCountFor(30, MovieLengthSeconds), policy, endSpan);
    }

    private void RefreshMoviePlan()
    {
        if (!MovieTargetChosen)
        {
            MovieSummaryText = "";
            MovieEstimateText = "";
            MovieLongWarning = "";
            return;
        }
        var plan = BuildMoviePlan();
        if (plan is null) return;
        double z0 = CameraMath.ZoomForSpanString(plan.StartScene.HorizontalSpan);
        double z1 = CameraMath.ZoomForSpanString(plan.EndSpan);
        MovieSummaryText = $"Zoom ×{MovieJobRunner.FormatZoom(z0)} → ×{MovieJobRunner.FormatZoom(z1)}" +
            $" in {MovieLengthSeconds} seconds ({_movieSpeedLabel} speed)";
        StartEstimate(plan);
    }

    private void StartEstimate(MoviePlan plan)
    {
        _estimateCts?.Cancel();
        int gen = ++_estimateGeneration;
        var cts = new CancellationTokenSource();
        _estimateCts = cts;
        _currentEstimate = null;
        MovieEstimateText = "Measuring how long this will take...";
        MovieLongWarning = "";
        var quality = MovieUseFasterQuality ? RenderQuality.Preview : RenderQuality.Final;
        _ = Task.Run(async () =>
        {
            try
            {
                var est = await MovieEstimate.MeasureAsync(MovieRenderer, plan, quality, cts.Token);
                Dispatcher.UIThread.Post(() =>
                {
                    if (gen != _estimateGeneration) return;
                    _currentEstimate = est;
                    MovieEstimateText = "About " + FormatDuration(est.EstimatedSeconds) + " to make";
                    MovieLongWarning = est.EstimatedSeconds > 1800
                        ? "That's a really long wait — over 30 minutes! You can still make it, or tap 'Make it faster'."
                        : "";
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (gen == _estimateGeneration)
                        MovieEstimateText = "Couldn't measure the time — the movie will still work.";
                });
            }
        });
    }

    private void OnMovieProgress(MovieProgress p)
    {
        MovieFramesDone = p.FramesDone;
        MovieTotalFrames = p.TotalFrames;
        MovieProgressText = $"Making your movie... {p.FramesDone} of {p.TotalFrames} frames" +
            $" • {FormatDuration(p.Elapsed.TotalSeconds)} gone" +
            (p.EstimatedRemaining is { } r ? $" • about {FormatDuration(r.TotalSeconds)} to go" : "");
    }

    private static string FormatDuration(double seconds)
    {
        seconds = Math.Max(0, seconds);
        if (seconds < 90) return $"{Math.Max(1, (int)Math.Round(seconds))} seconds";
        if (seconds < 5400) return $"{(int)Math.Round(seconds / 60.0)} minutes";
        return $"{(seconds / 3600.0).ToString("0.0", CultureInfo.InvariantCulture)} hours";
    }

    public void ClosePanels()
    {
        IsSpotsOpen = false;
        IsSaveSpotOpen = false;
        if (IsDeleteConfirmOpen) CancelDeleteSpot();
        IsMovieOpen = false;
        IsPickingMovieTarget = false;
    }

    // ---------------- keyboard ----------------

    public void PanByKeys(double dxPx, double dyPx)
    {
        StopAnimation(commit: false);
        BeginGesture("pan");
        // Arrow keys move the VIEW in the arrow's direction (dxPx/dyPx are
        // signed: Right = +x, Down = +y on screen). PanByPixels applies
        // (-dx, +dy) to the center, so both signs flip here.
        _camera.PanByPixels(-dxPx, -dyPx, _viewW);
        _cameraDirty = true;
        UpdateTransform();
        UpdateStatus();
        ThrottledPreview();
        _softCommitTimer.Stop();
        _softCommitTimer.Start();
    }

    // ---------------- preferences / palette ----------------

    private void SelectPalette(PaletteDef def)
    {
        if (SelectedPalette.Id != def.Id)
            SelectedPalette = def;
    }

    partial void OnSelectedPaletteChanged(PaletteDef value)
    {
        _paletteId = value.Id;
        if (_initializing || _designMode) return;
        // Instant recolor from cached iteration data — no re-render.
        if (_lastResult is not null && _lastResultScene is not null)
        {
            var bgra = Palettes.ColorizeToArray(
                _lastResult.Counts, _lastResult.Smooth, _lastResult.Stats.IterationCap, _paletteId, _interiorColorId);
            ApplyFrame(_generation, _lastResult, bgra, _lastResultScene, isFinal: true);
        }
        // Palette lives in the scene, but changing it is not a gesture:
        // amend the current entry (or just the session, mid-gesture).
        var scene = CurrentSceneSnapshot();
        bool midGesture = _gestureActive;
        _ = Task.Run(() =>
        {
            if (midGesture) _store.SaveScene(scene);
            else _store.AmendCurrentHistoryEntry(scene, null);
        });
        UpdateStatus();
    }

    [RelayCommand]
    private void SetInteriorColor(string id)
    {
        var normalized = InteriorColors.Normalize(id);
        if (InteriorColorId != normalized) InteriorColorId = normalized;
    }

    partial void OnInteriorColorIdChanged(string value)
    {
        OnPropertyChanged(nameof(InteriorBlackLabel));
        OnPropertyChanged(nameof(InteriorWhiteLabel));
        if (_initializing || _designMode) return;
        // Preference only: lives outside the scene and history (unlike the
        // palette), so no scene amend — just persist it.
        _ = Task.Run(() => _store.SetPreference(InteriorColorPrefKey, value));
        // Instant recolor from cached iteration data — no re-render.
        if (_lastResult is not null && _lastResultScene is not null)
        {
            var bgra = Palettes.ColorizeToArray(
                _lastResult.Counts, _lastResult.Smooth, _lastResult.Stats.IterationCap, _paletteId, value);
            ApplyFrame(_generation, _lastResult, bgra, _lastResultScene, isFinal: true);
        }
    }

    partial void OnWheelSpeedPercentChanged(double value)
    {
        double t = Math.Clamp(value, 0, 100) / 100.0;
        _wheelFactor = Math.Exp(Math.Log(1.2) + (Math.Log(4.0) - Math.Log(1.2)) * t);
        _prefsDirty = true;
    }

    private static double FactorToPercent(double factor) =>
        100.0 * (Math.Log(factor) - Math.Log(1.2)) / (Math.Log(4.0) - Math.Log(1.2));

    // ---------------- collections ----------------

    private void RefreshFilmstrip()
    {
        long? currentId = _store.CurrentHistoryEntryId;
        Filmstrip.Clear();
        foreach (var entry in _store.GetHistory())
        {
            var item = new ThumbItem
            {
                Id = entry.Id,
                Scene = entry.Scene,
                Title = FormatZoom(entry.Scene.Zoom),
                Thumbnail = LoadBitmap(entry.ThumbnailPng),
                IsCurrent = entry.Id == currentId,
            };
            item.PrimaryCommand = new RelayCommand(() => JumpToEntry(item));
            Filmstrip.Add(item);
        }
    }

    private void RefreshSpots()
    {
        Spots.Clear();
        foreach (var spot in _store.ListSpots())
        {
            var item = new ThumbItem
            {
                Id = spot.Id,
                Scene = spot.Scene,
                Title = spot.Name,
                Thumbnail = LoadBitmap(spot.ThumbnailPng),
            };
            item.PrimaryCommand = new RelayCommand(() => GoToSpot(item));
            item.DeleteCommand = new RelayCommand(() => AskDeleteSpot(item));
            Spots.Add(item);
        }
    }

    private void RefreshNavState()
    {
        var history = _store.GetHistory();
        long? currentId = _store.CurrentHistoryEntryId;
        int idx = -1;
        for (int i = 0; i < history.Count; i++)
            if (history[i].Id == currentId) { idx = i; break; }
        CanUndo = idx > 0;
        CanRedo = idx >= 0 && idx < history.Count - 1;
    }

    private static Bitmap? LoadBitmap(byte[]? png)
    {
        if (png is null || png.Length == 0) return null;
        try { return new Bitmap(new MemoryStream(png)); }
        catch { return null; }
    }

    // ---------------- lifecycle ----------------

    private void SaveBackup()
    {
        try { _store.BackupTo(StatePaths.BackupDbPath); }
        catch { /* backup failure must never take the app down */ }
    }

    public void OnWindowClosed()
    {
        try
        {
            _store.SaveScene(CurrentSceneSnapshot());
            SaveBackup();
            _store.PruneOrphanSnapshots();
        }
        catch { /* closing anyway */ }
    }

    public void Dispose()
    {
        _animTimer.Stop();
        _checkpointTimer.Stop();
        _backupTimer.Stop();
        _renderCts?.Cancel();
        _movieCts?.Cancel();
        _estimateCts?.Cancel();
        Lab?.Dispose();
        _store.Dispose();
    }
}
