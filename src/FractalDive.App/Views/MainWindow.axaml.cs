using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using FractalDive.App.ViewModels;

namespace FractalDive.App.Views;

/// <summary>
/// Canvas input wiring: forwards pointer/keyboard gestures to the
/// ViewModel in RENDER pixels (logical size × RenderScaling, matching the
/// bitmap the VM renders). Mouse Back/Forward buttons map to Undo/Redo
/// while the app has focus (Scott requirement / Astra §5).
/// </summary>
public partial class MainWindow : Window
{
    private MainViewModel? _vm;
    private bool _panning;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Opened += (_, _) => CanvasHost.Focus();
        Closed += (_, _) => _vm?.OnWindowClosed();
        CanvasHost.SizeChanged += OnCanvasSizeChanged;
        FractalImage.PointerPressed += OnCanvasPointerPressed;
        FractalImage.PointerMoved += OnCanvasPointerMoved;
        FractalImage.PointerReleased += OnCanvasPointerReleased;
        FractalImage.PointerWheelChanged += OnCanvasWheel;
        FractalImage.DoubleTapped += OnCanvasDoubleTapped;
        AddHandler(PointerPressedEvent, OnAnyPointerPressed, RoutingStrategies.Tunnel);
        KeyDown += OnKeyDown;
    }

    private double Scale => RenderScaling;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm || ReferenceEquals(_vm, vm)) return;
        _vm = vm;
        vm.TransformChanged += m => FractalImage.RenderTransform = new MatrixTransform(m);
        vm.FrameUpdated += () => FractalImage.InvalidateVisual();
        if (CanvasHost.Bounds.Width > 0)
            vm.SetViewportSize(CanvasHost.Bounds.Width * Scale, CanvasHost.Bounds.Height * Scale);
    }

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e) =>
        _vm?.SetViewportSize(e.NewSize.Width * Scale, e.NewSize.Height * Scale);

    private (double X, double Y) RenderPos(PointerEventArgs e)
    {
        // Round 8 fix: positions MUST come from the untransformed host.
        // FractalImage carries the frame-compensation RenderTransform
        // during every gesture, and GetPosition(visual) returns coordinates
        // in that visual's PRE-transform local space (Avalonia maps the
        // point through TransformToVisual, RenderTransform included).
        // Reading positions against the image therefore fed the camera
        // pixels of the DISPLAYED frame instead of the current view:
        // the zoom anchor walked as the transform evolved (shake), and
        // sustained zooming walked the view off its target into blank
        // exterior or the black interior. CanvasHost has no transform
        // and exactly overlays the image's layout box, so its space is
        // the current camera's host space.
        var p = e.GetPosition(CanvasHost);
        return (p.X * Scale, p.Y * Scale);
    }

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        CanvasHost.Focus();
        var point = e.GetCurrentPoint(FractalImage);
        var (px, py) = RenderPos(e);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            _vm.RightClickZoomOut(px, py);
            e.Handled = true;
            return;
        }
        if (point.Properties.IsLeftButtonPressed && _vm.TryMoviePick(px, py))
        {
            e.Handled = true;
            return;
        }
        if (point.Properties.IsLeftButtonPressed)
        {
            _panning = true;
            e.Pointer.Capture(FractalImage);
            _vm.BeginPan(px, py);
            e.Handled = true;
        }
    }

    private void OnCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_panning || _vm is null) return;
        var (px, py) = RenderPos(e);
        _vm.PanTo(px, py);
    }

    private void OnCanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_panning || _vm is null) return;
        _panning = false;
        _vm.EndPan();
    }

    private void OnCanvasWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is null) return;
        var (px, py) = RenderPos(e);
        _vm.OnWheel(px, py, e.Delta.Y);
        e.Handled = true;
    }

    private void OnCanvasDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null) return;
        var p = e.GetPosition(CanvasHost);
        _vm.DoubleTapZoom(p.X * Scale, p.Y * Scale);
        e.Handled = true;
    }

    private void OnAnyPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.XButton1Pressed)
        {
            if (_vm.IsLabOpen) _vm.LabUndo(); else _vm.UndoCommand.Execute(null);
            e.Handled = true;
        }
        else if (kind == PointerUpdateKind.XButton2Pressed)
        {
            if (_vm.IsLabOpen) _vm.LabRedo(); else _vm.RedoCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        var focused = FocusManager?.GetFocusedElement();
        const double step = 60;
        if (_vm.IsLabOpen)
        {
            if (focused is TextBox) return; // typing an equation: leave keys alone
            var lab = _vm.Lab;
            switch (e.Key)
            {
                case Key.Space when focused is not Button:
                    lab?.StopCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    _vm.ExitLab();
                    e.Handled = true;
                    break;
                case Key.Left:
                    lab?.PanByKeys(-step, 0);
                    e.Handled = true;
                    break;
                case Key.Right:
                    lab?.PanByKeys(step, 0);
                    e.Handled = true;
                    break;
                case Key.Up:
                    lab?.PanByKeys(0, -step);
                    e.Handled = true;
                    break;
                case Key.Down:
                    lab?.PanByKeys(0, step);
                    e.Handled = true;
                    break;
                case Key.OemPlus:
                case Key.Add:
                    lab?.ZoomInCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.OemMinus:
                case Key.Subtract:
                    lab?.ZoomOutCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
            return;
        }
        if (focused is TextBox) return; // typing a spot name: leave keys alone
        switch (e.Key)
        {
            case Key.Space when focused is not Button:
                _vm.StopCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                _vm.ClosePanels();
                e.Handled = true;
                break;
            case Key.Left:
                _vm.PanByKeys(-step, 0);
                e.Handled = true;
                break;
            case Key.Right:
                _vm.PanByKeys(step, 0);
                e.Handled = true;
                break;
            case Key.Up:
                _vm.PanByKeys(0, -step);
                e.Handled = true;
                break;
            case Key.Down:
                _vm.PanByKeys(0, step);
                e.Handled = true;
                break;
            case Key.OemPlus:
            case Key.Add:
                _vm.ZoomInCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.OemMinus:
            case Key.Subtract:
                _vm.ZoomOutCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
