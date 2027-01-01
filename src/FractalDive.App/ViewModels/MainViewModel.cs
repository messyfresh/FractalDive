using System.Collections.ObjectModel;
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
using FractalDive.Core;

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
    private readonly SceneStore _store;
    private readonly bool _designMode;
    private ComputeSharpRenderer? _rendererCache;
    private ComputeSharpRenderer Renderer => _rendererCache ??= new ComputeSharpRenderer();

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
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private bool _isSpotsOpen;
    [ObservableProperty] private bool _isSaveSpotOpen;
    [ObservableProperty] private string _saveSpotName = "";
    [ObservableProperty] private bool _isDeleteConfirmOpen;

    public ObservableCollection<PaletteItem> PaletteList { get; } = [];
    public ObservableCollection<FamilyItem> FamilyList { get; } = [];
    public ObservableCollection<ThumbItem> Filmstrip { get; } = [];
    public ObservableCollection<ThumbItem> Spots { get; } = [];

    public MainViewModel()
    {
        _designMode = Design.IsDesignMode;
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
        _camera = FractalCamera.FromStrings(def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan);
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
        int gen = Interlocked.Increment(ref _generation);
        _renderCts?.Cancel();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        var scene = CurrentSceneSnapshot();
        string palette = _paletteId;
        int cap = IterationPolicy.CapForZoom(_camera.ZoomRatio());
        int w = _viewW, h = _viewH;
        IsRendering = true;
        UpdateStatus();
        _ = Task.Run(async () =>
        {
            try
            {
                if (w > 640 || h > 360)
                {
                    int pw = Math.Max(160, w / 3), ph = Math.Max(90, h / 3);
                    int pcap = Math.Min(cap, 400);
                    var preview = await Renderer.RenderAsync(
                        RenderRequest.FromScene(scene, pw, ph, pcap, RenderQuality.Preview), cts.Token);
                    var pbgra = Palettes.ColorizeToArray(preview.Counts, preview.Smooth, pcap, palette);
                    Dispatcher.UIThread.Post(() => ApplyFrame(gen, preview, pbgra, scene, isFinal: false));
                }
                var final = await Renderer.RenderAsync(
                    RenderRequest.FromScene(scene, w, h, cap, RenderQuality.Final), cts.Token);
                var fbgra = Palettes.ColorizeToArray(final.Counts, final.Smooth, cap, palette);
                Dispatcher.UIThread.Post(() => ApplyFrame(gen, final, fbgra, scene, isFinal: true));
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
        });
    }

    private void ApplyFrame(int gen, RenderResult result, byte[] bgra, SceneSnapshot scene, bool isFinal)
    {
        if (gen != _generation) return; // stale frame: discard
        if (CurrentBitmap is null
            || CurrentBitmap.PixelSize.Width != result.Width
            || CurrentBitmap.PixelSize.Height != result.Height)
        {
            CurrentBitmap = new WriteableBitmap(
                new PixelSize(result.Width, result.Height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul);
        }
        using (var fb = CurrentBitmap.Lock())
        {
            int rowBytes = result.Width * 4;
            for (int y = 0; y < result.Height; y++)
                Marshal.Copy(bgra, y * rowBytes,
                    fb.Address + y * fb.RowBytes, rowBytes);
        }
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
            _lastResult.Counts, _lastResult.Smooth, _lastResult.Stats.IterationCap, _paletteId);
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
            _cameraDirty = true;
            UpdateTransform();
            UpdateStatus();
            EndGesture();
            return;
        }
        double step = diff * 0.22; // exponential approach in the log domain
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
        _camera = FractalCamera.FromStrings(def.DefaultCenterX, def.DefaultCenterY, def.DefaultSpan);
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

    public void ClosePanels()
    {
        IsSpotsOpen = false;
        IsSaveSpotOpen = false;
        if (IsDeleteConfirmOpen) CancelDeleteSpot();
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
                _lastResult.Counts, _lastResult.Smooth, _lastResult.Stats.IterationCap, _paletteId);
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
        _store.Dispose();
    }
}
