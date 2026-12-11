using System.Linq;
using System.Text;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

/// <summary>Reads the frame-timings window's text, as the last <c>Layout</c> wrote it, back as one string per piece.</summary>
internal static class TimingText
{
    /// <summary>Every finished piece in the window's text buffer, in the order written.</summary>
    public static string[] Lines(Overlay overlay)
    {
        byte[] written = overlay.Timings.Text.Written.ToArray();
        Assert.True(written.Length == 0 || written[^1] == 0, "The text buffer ends inside a piece.");
        return [.. Encoding.UTF8.GetString(written).Split('\0').SkipLast(1)];
    }
}
