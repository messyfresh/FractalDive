using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using FractalDive.App.ViewModels;

namespace FractalDive.App.Views;

/// <summary>
/// Equation Lab canvas/view wiring: mirrors MainWindow's pointer/keyboard
/// forwarding to the LabViewModel (coordinates in RENDER pixels via
/// RenderScaling), Enter in the equation box = Try It, and the message
/// line's Foreground follows IsError (set here on property change — the
/// simplest working approach without a converter).
/// </summary>
public partial class LabView : UserControl
{
    private static readonly IBrush OkMessageBrush =
        new SolidColorBrush(Color.FromRgb(0x90, 0xEE, 0x90));
    private static readonly IBrush ErrorMessageBrush = Brushes.OrangeRed;

    private LabViewModel? _vm;
    private bool _panning;

    public LabView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        LabCanvasHost.SizeChanged += OnCanvasSizeChanged;
        LabImage.PointerPressed += OnCanvasPointerPressed;
        LabImage.PointerMoved += OnCanvasPointerMoved;
        LabImage.PointerReleased += OnCanvasPointerReleased;
        LabImage.PointerWheelChanged += OnCanvasWheel;
        LabImage.DoubleTapped += OnCanvasDoubleTapped;
        EquationBox.KeyDown += OnEquationKeyDown;
        UpdateMessageColor();
    }

    private double Scale => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.FrameUpdated -= OnFrameUpdated;
            _vm.TransformChanged -= OnTransformChanged;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        _vm = DataContext as LabViewModel;
        if (_vm is not null)
        {
            _vm.FrameUpdated += OnFrameUpdated;
            _vm.TransformChanged += OnTransformChanged;
            _vm.PropertyChanged += OnVmPropertyChanged;
            if (LabCanvasHost.Bounds.Width > 0)
                _vm.SetViewportSize(LabCanvasHost.Bounds.Width * Scale, LabCanvasHost.Bounds.Height * Scale);
        }
        else
        {
            LabImage.RenderTransform = null;
        }
        UpdateMessageColor();
    }

    private void OnFrameUpdated() => LabImage.InvalidateVisual();

    private void OnTransformChanged(Matrix m) =>
        LabImage.RenderTransform = new MatrixTransform(m);

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LabViewModel.IsError))
            UpdateMessageColor();
    }

    private void UpdateMessageColor()
    {
        if (MessageBlock is null) return;
        MessageBlock.Foreground = _vm is { IsError: true } ? ErrorMessageBrush : OkMessageBrush;
    }

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e) =>
        _vm?.SetViewportSize(e.NewSize.Width * Scale, e.NewSize.Height * Scale);

    private (double X, double Y) RenderPos(PointerEventArgs e)
    {
        // Round 8 fix (same defect as MainWindow): positions must come
        // from the untransformed host. LabImage carries the frame-
        // compensation RenderTransform during gestures, and GetPosition
        // returns pre-transform local coordinates for the visual it is
        // given — reading against the image fed the camera displayed-
        // frame pixels instead of current-view pixels (anchor walk /
        // shake / view sliding off target). LabCanvasHost has no
        // transform and exactly overlays the image's layout box.
        var p = e.GetPosition(LabCanvasHost);
        return (p.X * Scale, p.Y * Scale);
    }

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        LabCanvasHost.Focus();
        var point = e.GetCurrentPoint(LabImage);
        var (px, py) = RenderPos(e);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            _vm.RightClickZoomOut(px, py);
            e.Handled = true;
            return;
        }
        if (point.Properties.IsLeftButtonPressed)
        {
            _panning = true;
            e.Pointer.Capture(LabImage);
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
        var p = e.GetPosition(LabCanvasHost);
        _vm.DoubleTapZoom(p.X * Scale, p.Y * Scale);
        e.Handled = true;
    }

    private void OnEquationKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.Key != Key.Enter) return;
        _vm.EquationInput = EquationBox.Text ?? "";
        if (_vm.TryItCommand.CanExecute(null))
            _vm.TryItCommand.Execute(null);
        e.Handled = true;
    }
}
