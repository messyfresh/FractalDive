using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FractalDive.Core;

namespace FractalDive.App.ViewModels;

/// <summary>A palette button: name + a swatch sampled from the gradient.</summary>
public sealed class PaletteItem
{
    public PaletteItem(PaletteDef def, Action<PaletteDef> onSelect)
    {
        Def = def;
        var (r, g, b) = Palettes.Sample(def, 0.62);
        Swatch = new SolidColorBrush(Color.FromRgb(
            (byte)(r * 255), (byte)(g * 255), (byte)(b * 255)));
        SelectCommand = new RelayCommand(() => onSelect(def));
    }

    public PaletteDef Def { get; }
    public string Name => Def.Name;
    public IBrush Swatch { get; }
    public ICommand SelectCommand { get; }
}

/// <summary>A fractal-family button (Mandelbrot, Tricorn, …).</summary>
public sealed partial class FamilyItem : ObservableObject
{
    public FamilyItem(FractalDef def, Action<FamilyItem> onSelect)
    {
        Def = def;
        SelectCommand = new RelayCommand(() => onSelect(this));
    }

    public FractalDef Def { get; }
    public string Name => Def.Name;
    public ICommand SelectCommand { get; }

    [ObservableProperty]
    private bool _isCurrent;

    /// <summary>Kid-readable marker under the name.</summary>
    public string Marker => IsCurrent ? "▼ showing" : "";

    partial void OnIsCurrentChanged(bool value) => OnPropertyChanged(nameof(Marker));
}

/// <summary>One filmstrip or spot-gallery tile.</summary>
public sealed partial class ThumbItem : ObservableObject
{
    public long Id { get; init; }
    public SceneSnapshot Scene { get; init; } = null!;
    public string Title { get; init; } = "";
    public Bitmap? Thumbnail { get; init; }
    public ICommand? PrimaryCommand { get; set; }
    public ICommand? DeleteCommand { get; set; }

    [ObservableProperty]
    private bool _isCurrent;

    public IBrush FrameBrush => IsCurrent ? Brushes.DodgerBlue : Brushes.Transparent;

    partial void OnIsCurrentChanged(bool value) => OnPropertyChanged(nameof(FrameBrush));
}
