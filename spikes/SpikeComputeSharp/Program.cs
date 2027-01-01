using ComputeSharp;
using static View;

GraphicsDevice device = GraphicsDevice.GetDefault();
Console.WriteLine($"DEVICE={device.Name}");
if (!device.IsDoublePrecisionSupportAvailable())
    throw new NotSupportedException("FP64 unavailable");
double[] data = Orbit();
using var orbit = device.AllocateReadOnlyBuffer(data);
using var pixels = device.AllocateReadWriteBuffer<Pixel>(Width * Height);
var kernel = new Perturb(orbit, pixels, Width, Height, SpanX, SpanY, Limit, data.Length / 2 - 1);
return Benchmark.Run(args, frame =>
{
    device.For(Width, Height, kernel);
    pixels.CopyTo(frame);
});

[ThreadGroupSize(16, 8, 1)]
[RequiresDoublePrecisionSupport]
[GeneratedComputeShaderDescriptor]
readonly partial struct Perturb(ReadOnlyBuffer<double> orbit, ReadWriteBuffer<Pixel> pixels,
    int width, int height, double spanX, double spanY, int limit, int last) : IComputeShader
{
    public void Execute()
    {
        int x = ThreadIds.X, y = ThreadIds.Y;
        double cx = (((double)x + 0.5) / width - 0.5) * spanX;
        double cy = (0.5 - ((double)y + 0.5) / height) * spanY;
        double dr = 0, di = 0;
        int m = 0;
        Pixel pixel;
        pixel.Count = limit;
        pixel.Smooth = -1;
        for (int n = 1; n <= limit; n++)
        {
            double r = orbit[2 * m], i = orbit[2 * m + 1];
            double nextR = 2 * (r * dr - i * di) + (dr * dr - di * di) + cx;
            di = 2 * (r * di + i * dr) + 2 * dr * di + cy;
            dr = nextR;
            m++;
            double zr = orbit[2 * m] + dr, zi = orbit[2 * m + 1] + di;
            double norm = zr * zr + zi * zi;
            if (norm < dr * dr + di * di)
            {
                dr = zr;
                di = zi;
                m = 0;
            }
            if (norm > 4)
            {
                pixel.Count = n;
                pixel.Smooth = n + 1 - Hlsl.Log2(0.5f * Hlsl.Log2((float)norm));
                break;
            }
            if (m == last) break;
        }
        pixels[y * width + x] = pixel;
    }
}
