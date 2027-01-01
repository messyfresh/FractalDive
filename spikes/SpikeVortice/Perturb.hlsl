struct Pixel { int Count; float Smooth; };
StructuredBuffer<double> orbit : register(t0);
RWStructuredBuffer<Pixel> pixels : register(u0);
cbuffer View : register(b0)
{
    double spanX, spanY;
    int width, height, limit, last;
};

[numthreads(16, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int x = id.x, y = id.y;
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
            pixel.Smooth = n + 1 - log2(0.5f * log2((float)norm));
            break;
        }
        if (m == last) break;
    }
    pixels[y * width + x] = pixel;
}
