using System.IO.Compression;

namespace FractalDive.Core;

/// <summary>
/// Minimal PNG encoder (8-bit RGB, no filtering) for history/spot thumbnails.
/// Kept dependency-free so Core needs no imaging stack: zlib stream is a
/// 2-byte header + raw DeflateStream output + Adler-32 trailer.
/// </summary>
public static class PngWriter
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] EncodeBgra(int width, int height, ReadOnlySpan<byte> bgra)
    {
        if (bgra.Length < width * height * 4)
            throw new ArgumentException("BGRA buffer smaller than width*height*4.", nameof(bgra));

        // Scanlines: filter byte 0, then RGB per pixel.
        var raw = new byte[height * (1 + width * 3)];
        for (int y = 0; y < height; y++)
        {
            int rowStart = y * (1 + width * 3);
            raw[rowStart] = 0;
            for (int x = 0; x < width; x++)
            {
                int src = (y * width + x) * 4;
                int dst = rowStart + 1 + x * 3;
                raw[dst] = bgra[src + 2];     // R
                raw[dst + 1] = bgra[src + 1]; // G
                raw[dst + 2] = bgra[src];     // B
            }
        }

        byte[] zlib;
        using (var ms = new MemoryStream())
        {
            ms.WriteByte(0x78);
            ms.WriteByte(0x9C);
            using (var deflate = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                deflate.Write(raw, 0, raw.Length);
            uint adler = Adler32(raw);
            ms.WriteByte((byte)(adler >> 24));
            ms.WriteByte((byte)(adler >> 16));
            ms.WriteByte((byte)(adler >> 8));
            ms.WriteByte((byte)adler);
            zlib = ms.ToArray();
        }

        using var outMs = new MemoryStream();
        outMs.Write(Signature, 0, Signature.Length);
        var ihdr = new byte[13];
        WriteU32(ihdr, 0, (uint)width);
        WriteU32(ihdr, 4, (uint)height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // color type RGB
        ihdr[10] = 0; // compression
        ihdr[11] = 0; // filter
        ihdr[12] = 0; // interlace
        WriteChunk(outMs, "IHDR", ihdr);
        WriteChunk(outMs, "IDAT", zlib);
        WriteChunk(outMs, "IEND", []);
        return outMs.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var len = new byte[4];
        WriteU32(len, 0, (uint)data.Length);
        stream.Write(len, 0, 4);
        var typeBytes = new byte[4];
        for (int i = 0; i < 4; i++) typeBytes[i] = (byte)type[i];
        stream.Write(typeBytes, 0, 4);
        stream.Write(data, 0, data.Length);
        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, typeBytes);
        crc = UpdateCrc(crc, data);
        var crcBytes = new byte[4];
        WriteU32(crcBytes, 0, crc ^ 0xFFFFFFFFu);
        stream.Write(crcBytes, 0, 4);
    }

    private static void WriteU32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint UpdateCrc(uint crc, byte[] data)
    {
        foreach (byte b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint Adler32(byte[] data)
    {
        const uint mod = 65521;
        uint a = 1, b = 0;
        foreach (byte x in data)
        {
            a = (a + x) % mod;
            b = (b + a) % mod;
        }
        return (b << 16) | a;
    }
}
