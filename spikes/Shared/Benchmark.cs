using System.Diagnostics;
using System.Globalization;
using static View;

public struct Pixel
{
    public int Count;
    public float Smooth;
}

static class Benchmark
{
    static int Direct(int x, int y)
    {
        decimal cr = decimal.Parse(Real, CultureInfo.InvariantCulture)
            + ((x + 0.5m) / Width - 0.5m) * Span;
        decimal ci = decimal.Parse(Imag, CultureInfo.InvariantCulture)
            + (0.5m - (y + 0.5m) / Height) * (Span * Height / Width);
        decimal r = 0, i = 0;
        for (int n = 1; n <= Limit; n++)
        {
            (r, i) = (r * r - i * i + cr, 2 * r * i + ci);
            if (r * r + i * i > 4) return n;
        }
        return Limit;
    }

    public static int Run(string[] args, Action<Pixel[]> render)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Pixel[] pixels = new Pixel[Width * Height];
        if (args is ["correctness"])
        {
            render(pixels);
            int samples = 0, mismatches = 0;
            for (int y = 27; y < Height; y += 54)
            for (int x = 32; x < Width; x += 64)
            {
                samples++;
                int gpu = pixels[y * Width + x].Count, expected = Direct(x, y);
                if (gpu == expected) continue;
                mismatches++;
                Console.WriteLine($"PIXEL=({x},{y}) GPU={gpu} REFERENCE={expected}");
            }
            Console.WriteLine($"SAMPLES={samples} MISMATCHES={mismatches}");
            return mismatches == 0 ? 0 : 1;
        }

        if (args is ["latency"])
        {
            double TimeFrame()
            {
                long start = Stopwatch.GetTimestamp();
                render(pixels);
                return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }

            double warm = TimeFrame();
            double[] times = new double[warm > 120000 ? 3 : 5];
            if (times.Length == 3) Console.WriteLine("Warm frame exceeded 120 s. Timing 3 frames.");
            for (int f = 0; f < times.Length; f++) times[f] = TimeFrame();
            double median = times.Order().ElementAt(times.Length / 2);
            string frames = string.Join(",", times.Select(t => t.ToString("F3")));
            Console.WriteLine($"FRAME_MS={frames} MEDIAN_MS={median:F3}");
            return 0;
        }
        Console.Error.WriteLine("Expected correctness or latency");
        return 2;
    }
}
