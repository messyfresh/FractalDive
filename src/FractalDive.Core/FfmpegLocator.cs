namespace FractalDive.Core;

/// <summary>
/// Locates the FFmpeg/ffprobe executables for the movie pipeline
/// (Round 5). Search order, per the Round 5 brief: (1) a copy bundled
/// next to the app, (2) the known full build at C:\FFMPEG\bin,
/// (3) anywhere on PATH. The path actually used is recorded in every
/// movie job log — a silent "some ffmpeg somewhere" is not acceptable
/// evidence for an encode.
/// </summary>
public static class FfmpegLocator
{
    public static string MissingFfmpegMessage { get; } =
        "Making movies requires a free program called FFmpeg. " + MissingToolHelp("ffmpeg.exe");

    public static string MissingFfprobeMessage { get; } =
        "FractalDive needs ffprobe to check the finished movie. It comes with FFmpeg. " +
        MissingToolHelp("ffprobe.exe");

    private static string MissingToolHelp(string fileName) =>
        $@"FractalDive looked for {fileName} next to the app, in C:\FFMPEG\bin, and on the system PATH but couldn't find it. " +
        "Install FFmpeg (for example, the free full build from gyan.dev). " +
        $@"Put {fileName} in C:\FFMPEG\bin or next to FractalDive, then try making the movie again. " +
        "You can still explore fractals without it.";

    public static string? FindFfmpeg() => Find("ffmpeg.exe");

    /// <summary>ffprobe: prefer the directory the chosen ffmpeg lives in, then the standard search.</summary>
    public static string? FindFfprobe()
    {
        string? ffmpeg = FindFfmpeg();
        if (ffmpeg is not null)
        {
            string sibling = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
            if (File.Exists(sibling)) return sibling;
        }
        return Find("ffprobe.exe");
    }

    private static string? Find(string fileName)
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, fileName);
        if (File.Exists(bundled)) return bundled;

        string known = Path.Combine(@"C:\FFMPEG\bin", fileName);
        if (File.Exists(known)) return known;

        string? pathVar = Environment.GetEnvironmentVariable("PATH");
        if (pathVar is not null)
        {
            foreach (string dir in pathVar.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                string candidate;
                try { candidate = Path.Combine(dir.Trim(), fileName); }
                catch { continue; }
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}
