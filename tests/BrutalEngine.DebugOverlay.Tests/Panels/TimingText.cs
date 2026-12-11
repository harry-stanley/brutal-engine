using System.Linq;
using System.Text;
using BrutalEngine.DebugOverlay.Internal;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

/// <summary>Reads a window's text, as the last <c>Layout</c> wrote it, back as one string per piece.</summary>
internal static class TimingText
{
    /// <summary>Every finished piece in the frame-timings window's text buffer, in the order written.</summary>
    public static string[] Lines(Overlay overlay) => Pieces(overlay.Timings.Text);

    /// <summary>Every finished piece in the log window's text buffer, in the order written.</summary>
    public static string[] LogLines(Overlay overlay) => Pieces(overlay.LogPanel.Text);

    /// <summary>Every finished piece in <paramref name="text"/>, in the order written.</summary>
    public static string[] Pieces(Utf8TextWriter text)
    {
        byte[] written = text.Written.ToArray();
        Assert.True(written.Length == 0 || written[^1] == 0, "The text buffer ends inside a piece.");
        return [.. Encoding.UTF8.GetString(written).Split('\0').SkipLast(1)];
    }
}
