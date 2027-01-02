using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FractalDive.Core;
using FractalDive.Core.Lab;

namespace FractalDive.App.ViewModels;

/// <summary>
/// The Equation Lab's UI brain: same previewâ†’final generation-tagged
/// rendering pipeline, same gesture / checkpoint-commit rhythm, same
/// palette-recolor-from-cache trick as the explorer, but backed by the
/// Lab's own <see cref="LabSession"/> (own DB, own camera, own history,
/// FP64 depth-capped) and its own <see cref="LabRenderer"/>.
/// </summary>
public partial class LabViewModel : ViewModelBase, IDisposable
{
    private const string WheelFactorPrefKey = "wheel_factor_per_notch";
    private const string InteriorColorPrefKey = "interior_color";
    private const string NoFp64Message =
        "The Equation Lab needs a graphics card with double precision.";

    private readonly Action _onExit;

    // Viewport in render pixels.
    private int _viewW = 960, _viewH = 540;
    private (int W, int H)? _pendingSize;

    // Rendering pipeline.
    private int _generation;
    private CancellationTokenSource? _renderCts;
    // Round 8: render coalescing, same contract as MainViewModel â€” a
    // request while a render is busy only marks a pending re-render;
    // the in-flight frame stays current-generation and is presented.
    private bool _renderBusy;
    private bool _renderPending;
    private RenderResult? _lastResult;
    private (string X, string Y, string Span)? _lastResultScene;
    private (string X, string Y, string Span) _displayedCamera = ("-0.5", "0", "3.5");
    private bool _hasFrame;

    // Gestures / animation.
    private bool _gestureActive;
    private string _gestureKind = "zoom";
    private FractalCamera _panStart = FractalCamera.FromStrings(
        LabSession.DefaultCenterX, LabSession.DefaultCenterY, LabSession.DefaultSpan);
    private double _panStartPx, _panStartPy;
    private bool _animating;
    private BigFloat _targetSpan = BigFloat.Parse(LabSession.DefaultSpan, 256);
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

    private bool _syncingPalette;
    private bool _disposed;

    /// <summary>Raised when a new frame's pixels are in CurrentBitmap (same instance): the view should invalidate the image.</summary>
    public event Action? FrameUpdated;
    /// <summary>Raised with the matrix that maps the displayed frame onto the current camera.</summary>
    public event Action<Matrix>? TransformChanged;

    public LabSession Session { get; }
    public LabRenderer Renderer { get; }

    [ObservableProperty] private WriteableBitmap? _currentBitmap;
    [ObservableProperty] private string _equationInput = "";
    [ObservableProperty] private string _currentEquationText = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private bool _isError;
    [ObservableProperty] private bool _isRendering;
    [ObservableProperty] private string _statusText = "Ready";
    [ObservableProperty] private string _zoomText = "";
    [ObservableProperty] private string _spanText = "";
    [ObservableProperty] private double _wheelSpeedPercent = 50;
    [ObservableProperty] private PaletteDef _selectedPalette = Palettes.Rainbow;
    [ObservableProperty] private string _interiorColorId = InteriorColors.BlackId;
    public string InteriorBlackLabel => InteriorColorId == InteriorColors.BlackId ? "✓ Black" : "Black";
    public string InteriorWhiteLabel => InteriorColorId == InteriorColors.WhiteId ? "✓ White" : "White";
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;

    public ObservableCollection<PaletteItem> PaletteList { get; } = [];
    public ObservableCollection<ExampleItem> ExampleList { get; } = [];

    public LabViewModel(double initialWheelFactor, Action onExit)
    {
        _onExit = onExit;
        Session = LabSession.OpenDefault();
        Renderer = new LabRenderer();

        foreach (var def in Palettes.All)
            PaletteList.Add(new PaletteItem(def, SelectPalette));
        foreach (var example in LabSession.Examples)
            ExampleList.Add(new ExampleItem(example, SelectExample));

        _selectedPalette = Palettes.Get(Session.PaletteId);
        _interiorColorId = InteriorColors.Normalize(Session.GetPreference(InteriorColorPrefKey));
        _equationInput = Session.DraftText;
        _currentEquationText = "Now showing: " + Session.EquationText;

        var cam = Session.Camera;
        _displayedCamera = (cam.CenterXString, cam.CenterYString, cam.SpanString);
        _panStart = cam.Clone();
        _targetSpan = cam.Span;

        // Wheel speed is Lab-local: prefer the Lab store's own persisted
        // value if one exists, else start from the explorer's current
        // wheel factor (the constructor argument).
        if (double.TryParse(Session.GetPreference(WheelFactorPrefKey),
                NumberStyles.Float, CultureInfo.InvariantCulture, out double storedFactor)
            && storedFactor is >= 1.2 and <= 4.0)
        {
            _wheelFactor = storedFactor;
        }
        else
        {
            _wheelFactor = Math.Clamp(initialWheelFactor, 1.2, 4.0);
        }
        _wheelSpeedPercent = FactorToPercent(_wheelFactor);

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _animTimer.Tick += (_, _) => AnimationTick();
        _checkpointTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _checkpointTimer.Tick += (_, _) => CheckpointTick();
        _sizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _sizeTimer.Tick += (_, _) => ApplyPendingSize();
        _softCommitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _softCommitTimer.Tick += (_, _) => { _softCommitTimer.Stop(); if (_gestureActive) EndGesture(); };
        _checkpointTimer.Start();

        if (!Renderer.HasDoublePrecision)
        {
            MessageText = NoFp64Message;
            IsError = true;
        }

        UpdateStatus();
        RefreshNavState();
    }

    // ---------------- examples / palette ----------------

    private void SelectExample(string text)
    {
        EquationInput = text;
        TryIt();
    }

    private void SelectPalette(PaletteDef def)
    {
        if (SelectedPalette.Id != def.Id)
            SelectedPalette = def;
    }

    partial void OnSelectedPaletteChanged(PaletteDef value)
    {
        if (_syncingPalette) return;
        Session.PaletteId = value.Id;
        // Instant recolor from cached iteration data â€” no re-render.
        if (_lastResult is not null && _lastResultScene is not null)
        {
            var bgra = Palettes.ColorizeToArray(
                _lastResult.Counts, _lastResult.Smooth, _lastResult.Stats.IterationCap, value.Id, _interiorColorId);
            ApplyFrame(_generation, _lastResult, bgra, _lastResultScene.Value, isFinal: true);
        }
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
        // Preference only: lives outside the scene and history (unlike the
        // palette), so no scene amend — just persist it.
        Session.SetPreference(InteriorColorPrefKey, value);
        // Instant recolor from cached iteration data — no re-render.
        if (_lastResult is not null && _lastResultScene is not null)
        {
            var bgra = Palettes.ColorizeToArray(
                _lastResult.Counts, _lastResult.Smooth, _lastResult.Stats.IterationCap,
                Session.PaletteId, value);
            ApplyFrame(_generation, _lastResult, bgra, _lastResultScene.Value, isFinal: true);
        }
    }

    private void SyncPaletteFromSession()
    {
        var def = Palettes.Get(Session.PaletteId);
        if (SelectedPalette.Id == def.Id) return;
        _syncingPalette = true;
        try { SelectedPalette = def; }
        finally { _syncingPalette = false; }
    }

    partial void OnWheelSpeedPercentChanged(double value)
    {
        double t = Math.Clamp(value, 0, 100) / 100.0;
        _wheelFactor = Math.Exp(Math.Log(1.2) + (Math.Log(4.0) - Math.Log(1.2)) * t);
        _prefsDirty = true;
    }

    private static double FactorToPercent(double factor) =>
        100.0 * (Math.Log(factor) - Math.Log(1.2)) / (Math.Log(4.0) - Math.Log(1.2));

    // ---------------- status ----------------

    private static string FormatZoom(double z)
    {
        if (z < 1e16) return "Ã—" + z.ToString("N0", CultureInfo.InvariantCulture);
        int exp = (int)Math.Floor(Math.Log10(z));
        double m = z / Math.Pow(10, exp);
        return $"Ã—{m:0.00}e{exp}";
    }

    private static string FormatSpan(string span)
    {
        if (span.Length <= 10) return span;
        double log10 = BigFloat.Parse(span, 64).Log2Approx() * Math.Log10(2.0);
        int exp = (int)Math.Floor(log10);
        double mantissa = Math.Pow(10.0, log10 - exp);
        if (mantissa >= 9.9995) { mantissa /= 10.0; exp++; }
        return $"{mantissa:0.00}e{exp}";
    }

    private void UpdateStatus()
    {
        var cam = Session.Camera;
        ZoomText = "Zoom " + FormatZoom(cam.ZoomRatio());
        SpanText = "Span " + FormatSpan(cam.SpanString);
        StatusText = IsRendering
            ? "Drawingâ€¦"
            : _lastResult is not null ? $"Ready Â· {_lastResult.Stats.Tier}" : "Ready";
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
        if (_disposed) return;
        if (!Renderer.HasDoublePrecision)
        {
            MessageText = NoFp64Message;
            IsError = true;
            IsRendering = false;
            UpdateStatus();
            return;
        }
        // Round 8: coalesce while busy instead of cancel-and-discard
        // (see MainViewModel.RequestRender for the full rationale), and
        // previews only while a gesture/animation is running.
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
        var program = Session.Program;
        var cam = Session.Camera;
        string cx = cam.CenterXString, cy = cam.CenterYString, span = cam.SpanString;
        string palette = Session.PaletteId;
        var interiorColorId = _interiorColorId;
        int cap = IterationPolicy.CapForZoom(cam.ZoomRatio());
        int w = _viewW, h = _viewH;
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
                    // Round 10: same smart-preview policy as the main explorer
                    // (the Lab had the identical flat-400 preview cap).
                    var smart = await SmartPreview.RenderAsync(
                        (c, token) => Renderer.RenderAsync(
                            new LabRenderRequest(program, cx, cy, span, pw, ph, c), token),
                        cap, cts.Token);
                    var preview = smart.Result;
                    var pbgra = Palettes.ColorizeToArray(preview.Counts, preview.Smooth, smart.CapUsed, palette, interiorColorId);
                    Dispatcher.UIThread.Post(() => ApplyFrame(gen, preview, pbgra, (cx, cy, span), isFinal: false));
                }
                if (!previewOnly)
                {
                    var final = await Renderer.RenderAsync(
                        new LabRenderRequest(program, cx, cy, span, w, h, cap), cts.Token);
                    var fbgra = Palettes.ColorizeToArray(final.Counts, final.Smooth, cap, palette, interiorColorId);
                    Dispatcher.UIThread.Post(() => ApplyFrame(gen, final, fbgra, (cx, cy, span), isFinal: true));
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

    private void ApplyFrame(int gen, RenderResult result, byte[] bgra,
        (string X, string Y, string Span) camera, bool isFinal)
    {
        if (gen != _generation) return; // stale frame: discard
        // Round 8 (zoom-start flicker fix, same as MainViewModel): fill
        // a size-changed replacement bitmap BEFORE assigning it to
        // CurrentBitmap â€” a fresh WriteableBitmap is zero-filled
        // (black) and the compositor can present it in between.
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
        _lastResultScene = camera;
        _displayedCamera = camera;
        _hasFrame = true;
        FrameUpdated?.Invoke();
        UpdateTransform();
        if (isFinal)
        {
            IsRendering = false;
            UpdateStatus();
        }
    }

    private void UpdateTransform()
    {
        if (!_hasFrame) return;
        var cam = Session.Camera;
        var (scale, tx, ty) = FrameTransform.Compute(
            _displayedCamera.X, _displayedCamera.Y, _displayedCamera.Span,
            cam.CenterXString, cam.CenterYString, cam.SpanString,
            _viewW, _viewH);
        TransformChanged?.Invoke(new Matrix(scale, 0, 0, scale, tx, ty));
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
        Session.CommitGesture(_gestureKind);
        _cameraDirty = false;
        RefreshNavState();
        UpdateStatus();
        RequestRender();
    }

    public void BeginPan(double px, double py)
    {
        if (_disposed) return;
        StopAnimation(commit: false);
        BeginGesture("pan");
        _panStart = Session.Camera.Clone();
        _panStartPx = px;
        _panStartPy = py;
    }

    public void PanTo(double px, double py)
    {
        if (_disposed || !_gestureActive) return;
        var cam = Session.Camera;
        cam.CopyFrom(_panStart);
        cam.PanByPixels(px - _panStartPx, py - _panStartPy, _viewW);
        _cameraDirty = true;
        UpdateTransform();
        UpdateStatus();
        ThrottledPreview();
    }

    public void EndPan() => EndGesture();

    public void OnWheel(double px, double py, double deltaY)
    {
        if (_disposed || deltaY == 0) return;
        if (!_animating)
        {
            BeginGesture("zoom");
            _animating = true;
            _targetSpan = Session.Camera.Span;
            _animTimer.Start();
        }
        var cam = Session.Camera;
        var (ax, ay) = cam.PixelToComplex(px, py, _viewW, _viewH);
        _anchorX = ax;
        _anchorY = ay;
        _anchorPx = px;
        _anchorPy = py;
        var newTarget = _targetSpan * BigFloat.FromDouble(
            Math.Pow(_wheelFactor, -deltaY), _targetSpan.Precision);
        // Bounded queue: never let pending motion exceed 24 doublings.
        double pending = Math.Abs(newTarget.Log2Approx() - cam.Log2Span());
        if (pending <= 24) _targetSpan = LabSession.ClampSpan(newTarget);
    }

    public void DoubleTapZoom(double px, double py) => StartAnchoredZoom(px, py, 2.5);

    public void RightClickZoomOut(double px, double py) => StartAnchoredZoom(px, py, 1.0 / 2.5);

    private void StartAnchoredZoom(double px, double py, double factor)
    {
        if (_disposed) return;
        if (!_animating)
        {
            BeginGesture("zoom");
            _animating = true;
            _targetSpan = Session.Camera.Span;
            _animTimer.Start();
        }
        var cam = Session.Camera;
        var (ax, ay) = cam.PixelToComplex(px, py, _viewW, _viewH);
        _anchorX = ax;
        _anchorY = ay;
        _anchorPx = px;
        _anchorPy = py;
        _targetSpan = LabSession.ClampSpan(_targetSpan
            / BigFloat.FromDouble(factor, _targetSpan.Precision));
    }

    private void AnimationTick()
    {
        var cam = Session.Camera;
        double logCur = cam.Log2Span();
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
        // Clock-driven exponential approach (Round 8, same change as
        // MainViewModel): step fraction from elapsed wall time
        // (tau ~ 65 ms), immune to timer coalescing judder.
        var now = DateTime.UtcNow;
        double dtMs = _lastTickUtc == DateTime.MinValue
            ? 16.7
            : Math.Clamp((now - _lastTickUtc).TotalMilliseconds, 1.0, 100.0);
        _lastTickUtc = now;
        double step = diff * (1.0 - Math.Exp(-dtMs / 65.0));
        ApplyAnchor(Session.Camera.SpanFromLog2(logCur + step));
        _cameraDirty = true;
        UpdateTransform();
        UpdateStatus();
        ThrottledPreview();
    }

    private void ApplyAnchor(BigFloat newSpan)
    {
        // Keep the anchor's complex point fixed under its pixel.
        Session.Camera.ZoomKeepingAnchor(_anchorX, _anchorY, _anchorPx, _anchorPy,
            _viewW, _viewH, LabSession.ClampSpan(newSpan));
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

    public void PanByKeys(double dxPx, double dyPx)
    {
        if (_disposed) return;
        StopAnimation(commit: false);
        BeginGesture("pan");
        // Arrow keys move the VIEW in the arrow's direction (dxPx/dyPx are
        // signed: Right = +x, Down = +y on screen). PanByPixels applies
        // (-dx, +dy) to the center, so both signs flip here.
        Session.Camera.PanByPixels(-dxPx, -dyPx, _viewW);
        _cameraDirty = true;
        UpdateTransform();
        UpdateStatus();
        ThrottledPreview();
        _softCommitTimer.Stop();
        _softCommitTimer.Start();
    }

    private void CheckpointTick()
    {
        if (_disposed) return;
        if (_cameraDirty)
        {
            _cameraDirty = false;
            Session.Checkpoint();
        }
        if (_prefsDirty)
        {
            _prefsDirty = false;
            Session.SetPreference(WheelFactorPrefKey,
                _wheelFactor.ToString(CultureInfo.InvariantCulture));
        }
    }

    // ---------------- history / commands ----------------

    private void RefreshNavState()
    {
        var history = Session.GetHistory();
        long? currentId = Session.CurrentHistoryEntryId;
        int idx = -1;
        for (int i = 0; i < history.Count; i++)
            if (history[i].Id == currentId) { idx = i; break; }
        CanUndo = idx > 0;
        CanRedo = idx >= 0 && idx < history.Count - 1;
    }

    private void StopPendingMotion()
    {
        StopAnimation(commit: false);
        if (_gestureActive)
        {
            _gestureActive = false;
            _softCommitTimer.Stop();
        }
    }

    [RelayCommand]
    private void TryIt()
    {
        if (_disposed) return;
        // Stop motion without committing/rendering: on failure the last-good
        // fractal on screen must stay exactly as it was.
        StopPendingMotion();
        var result = Session.TryApply(EquationInput);
        if (result.Success)
        {
            CurrentEquationText = "Now showing: " + Session.EquationText;
            MessageText = "Showing your new equation: " + Session.EquationText;
            IsError = false;
            _cameraDirty = false;
            RefreshNavState();
            UpdateStatus();
            RequestRender();
            return;
        }
        MessageText = result.Error ?? "That equation didn't work.";
        IsError = true;
    }

    [RelayCommand]
    private void BackToFractals()
    {
        if (_disposed) return;
        StopPendingMotion();
        // Flush the Lab-local wheel preference if a tick hasn't landed yet.
        if (_prefsDirty)
        {
            _prefsDirty = false;
            Session.SetPreference(WheelFactorPrefKey,
                _wheelFactor.ToString(CultureInfo.InvariantCulture));
        }
        Session.DraftText = EquationInput;
        Session.Checkpoint();
        _onExit();
    }

    [RelayCommand]
    private void ZoomIn() => StartAnchoredZoom(_viewW / 2.0, _viewH / 2.0, 2.0);

    [RelayCommand]
    private void ZoomOut() => StartAnchoredZoom(_viewW / 2.0, _viewH / 2.0, 0.5);

    [RelayCommand]
    private void ResetView()
    {
        if (_disposed) return;
        StopPendingMotion();
        Session.ResetView();
        _cameraDirty = false;
        RefreshNavState();
        UpdateStatus();
        RequestRender();
    }

    [RelayCommand]
    private void Stop()
    {
        if (_disposed) return;
        // Discard pending motion at the currently visible view.
        if (_animating)
        {
            _targetSpan = Session.Camera.Span;
            _animating = false;
            _animTimer.Stop();
        }
        _renderCts?.Cancel();
        if (_gestureActive) EndGesture();
        else RequestRender();
    }

    [RelayCommand]
    private void Undo()
    {
        if (_disposed) return;
        StopPendingMotion();
        var scene = Session.Undo();
        if (scene is not null)
        {
            SyncPaletteFromSession();
            _cameraDirty = false;
            UpdateStatus();
            RequestRender();
        }
        RefreshNavState();
    }

    [RelayCommand]
    private void Redo()
    {
        if (_disposed) return;
        StopPendingMotion();
        var scene = Session.Redo();
        if (scene is not null)
        {
            SyncPaletteFromSession();
            _cameraDirty = false;
            UpdateStatus();
            RequestRender();
        }
        RefreshNavState();
    }

    // ---------------- lifecycle ----------------

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _animTimer.Stop();
        _checkpointTimer.Stop();
        _sizeTimer.Stop();
        _softCommitTimer.Stop();
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = null;
        Session.Dispose();
    }
}

/// <summary>One-tap example equation button in the Lab.</summary>
public sealed class ExampleItem
{
    public ExampleItem(string equation, Action<string> onSelect)
    {
        Text = equation;
        SelectCommand = new RelayCommand(() => onSelect(equation));
    }

    public string Text { get; }
    public ICommand SelectCommand { get; }
}
