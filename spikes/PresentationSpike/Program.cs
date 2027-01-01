using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;

namespace PresentationSpike;

// Round 2 Task D spike (throwaway). Two jobs:
//  1. Probe Avalonia composition GPU interop on this machine and write the
//     facts (backend, compositor type, ICompositionGpuInterop support,
//     handle/semaphore types) to the file named by env FD_SPIKE_OUT.
//  2. Time the FALLBACK presentation path: fill a 1920x1080 WriteableBitmap
//     from a CPU frame buffer (lock + row copy) repeatedly, and report
//     per-frame copy cost. (GPU->CPU readback itself is timed by Task C.)
internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var outPath = Environment.GetEnvironmentVariable("FD_SPIKE_OUT")
                      ?? Path.Combine(Path.GetTempPath(), "fd-spike-probe.txt");
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            File.WriteAllText(outPath, "FATAL: " + ex + Environment.NewLine);
        }
    }

    private static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}

internal sealed class App : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new ProbeWindow();
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class ProbeWindow : Window
{
    private readonly Image _image = new() { Stretch = Avalonia.Media.Stretch.Fill };

    public ProbeWindow()
    {
        Width = 960;
        Height = 540;
        Title = "FractalDive Presentation Spike";
        Content = _image;
        Opened += async (_, _) => await RunProbeAsync();
    }

    private async Task RunProbeAsync()
    {
        var outPath = Environment.GetEnvironmentVariable("FD_SPIKE_OUT")
                      ?? Path.Combine(Path.GetTempPath(), "fd-spike-probe.txt");
        var lines = new List<string>();
        void Log(string s) { lines.Add(s); File.WriteAllLines(outPath, lines); }
        try
        {
            Log("probe started " + DateTime.Now.ToString("o"));
            var visual = ElementComposition.GetElementVisual(this);
            var compositor = visual?.Compositor;
            Log("compositor type: " + (compositor?.GetType().FullName ?? "null"));
            ICompositionGpuInterop? interop = null;
            if (compositor is not null)
                interop = await compositor.TryGetCompositionGpuInterop();
            if (interop is not null)
            {
                Log("ICompositionGpuInterop: SUPPORTED");
                Log("DeviceLuid: " + (interop.DeviceLuid is null
                    ? "null"
                    : Convert.ToHexString(interop.DeviceLuid)));
                Log("IsLost: " + interop.IsLost);
                // Probe every known external-image handle type for sync support.
                var fields = typeof(KnownPlatformGraphicsExternalImageHandleTypes)
                    .GetFields(System.Reflection.BindingFlags.Public |
                               System.Reflection.BindingFlags.Static)
                    .Where(f => f.FieldType == typeof(string));
                foreach (var f in fields)
                {
                    var handleType = (string)f.GetValue(null)!;
                    try
                    {
                        var caps = interop.GetSynchronizationCapabilities(handleType);
                        Log($"sync caps [{f.Name} = {handleType}]: {caps}");
                    }
                    catch (Exception ex)
                    {
                        Log($"sync caps [{f.Name} = {handleType}]: THREW {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
            else
            {
                Log("ICompositionGpuInterop: NOT available (TryGetCompositionGpuInterop returned null)");
            }

            // --- Fallback path timing: WriteableBitmap fill (lock + copy) ---
            const int W = 1920, H = 1080;
            var frame = new byte[W * H * 4];
            new Random(42).NextBytes(frame);
            var bmp = new WriteableBitmap(new PixelSize(W, H), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
            const int frames = 30;
            var times = new List<double>();
            for (int i = 0; i < frames; i++)
            {
                var sw = Stopwatch.StartNew();
                using (var fb = bmp.Lock())
                {
                    int rowBytes = fb.RowBytes;
                    for (int y = 0; y < H; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(
                            frame, y * W * 4, fb.Address + y * rowBytes, W * 4);
                    }
                }
                sw.Stop();
                times.Add(sw.Elapsed.TotalMilliseconds);
                if (i == 0) _image.Source = bmp;
                _image.InvalidateVisual();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
            times.Sort();
            Log($"writeablebitmap fill {W}x{H}: median_ms={times[frames / 2]:F2} " +
                $"min_ms={times[0]:F2} max_ms={times[^1]:F2} frames={frames}");
            Log("probe done");
        }
        catch (Exception ex)
        {
            Log("PROBE ERROR: " + ex);
        }
        Close();
    }
}
