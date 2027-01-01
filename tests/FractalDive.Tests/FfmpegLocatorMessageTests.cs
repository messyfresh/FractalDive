using FractalDive.Core;

namespace FractalDive.Tests;

public class FfmpegLocatorMessageTests
{
    [Fact]
    public void MissingFfmpegMessageExplainsWhereToPutFfmpeg() =>
        CheckMessage(FfmpegLocator.MissingFfmpegMessage, "FFmpeg");

    [Fact]
    public void MissingFfprobeMessageExplainsWhereToPutFfprobe() =>
        CheckMessage(FfmpegLocator.MissingFfprobeMessage, "ffprobe");

    private static void CheckMessage(string message, string tool)
    {
        Assert.NotEmpty(message);
        Assert.Contains(tool, message);
        Assert.Contains(@"C:\FFMPEG\bin", message);
        Assert.Contains("PATH", message);
        Assert.DoesNotContain("(bundled,", message);
    }
}
