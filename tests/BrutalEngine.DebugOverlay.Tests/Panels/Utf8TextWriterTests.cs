using System;
using System.Globalization;
using System.Text;
using BrutalEngine.DebugOverlay.Internal;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

public sealed class Utf8TextWriterTests
{
    /// <summary>Each kind of number, negatives included, and the invariant text expected for it.</summary>
    public static TheoryData<string, object, string> Numbers => new()
    {
        { "double", -1234.567, "-1234.57" },
        { "double", 16.666666, "16.67" },
        { "double", 0.005, "0.01" },
        { "long", -9_876_543_210L, "-9876543210" },
        { "long", 1_234_567L, "1234567" },
        { "int", -42, "-42" },
        { "int", 1_234_567, "1234567" },
    };

    [Theory]
    [MemberData(nameof(Numbers))]
    public void Numbers_FormatInvariant(string kind, object value, string expected)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = ".";
        culture.NumberFormat.NumberGroupSizes = [3];
        CultureInfo saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            var writer = new Utf8TextWriter(64);
            Append(writer, kind, value);

            Assert.True(writer.TryEndPiece(out ReadOnlySpan<byte> piece));
            Assert.Equal(expected, Encoding.UTF8.GetString(piece));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void EachPiece_EndsWithNul()
    {
        // Fills the buffer with non-zero bytes first, so a NUL found later was written, not left over from the allocation.
        var writer = new Utf8TextWriter(64);
        writer.Append(new string('X', 62));
        Assert.True(writer.TryEndPiece(out _));
        writer.Reset();

        writer.Append("Frame "u8);
        writer.Append(16.5);
        Assert.True(writer.TryEndPiece(out ReadOnlySpan<byte> first));
        writer.Append("é"u8);
        writer.Append(Chars("ü"));
        writer.Append(7);
        Assert.True(writer.TryEndPiece(out ReadOnlySpan<byte> second));

        Assert.Equal("Frame 16.50", Encoding.UTF8.GetString(first));
        Assert.Equal("éü7", Encoding.UTF8.GetString(second));
        Assert.Equal(0, ReadPastEnd(first));
        Assert.Equal(0, ReadPastEnd(second));

        // Each piece is its bytes and one NUL: 11 + 1, then 5 + 1.
        Assert.Equal(18, writer.Length);
    }

    [Fact]
    public void EachPiece_EmptyPieceIsJustNul()
    {
        var writer = new Utf8TextWriter(4);

        writer.Append((string?)null);
        Assert.True(writer.TryEndPiece(out ReadOnlySpan<byte> piece));

        Assert.Equal(0, piece.Length);
        Assert.Equal(1, writer.Length);
    }

    [Fact]
    public void PieceThatDoesNotFit_IsRefused()
    {
        // 16 bytes: "abcdefgh" + NUL takes 9, leaving 7.
        var writer = new Utf8TextWriter(16);
        writer.Append("abcdefgh"u8);
        Assert.True(writer.TryEndPiece(out _));

        // 7 bytes and its NUL need 8: refused whole, though its first part fitted.
        writer.Append("abc"u8);
        writer.Append(1234);
        Assert.False(writer.TryEndPiece(out ReadOnlySpan<byte> refused));
        Assert.Equal(0, refused.Length);
        Assert.Equal(9, writer.Length);

        // Every kind refuses on its own too.
        AssertRefused(writer, w => w.Append(123_456_789.0));
        AssertRefused(writer, w => w.Append(12_345_678L));
        AssertRefused(writer, w => w.Append(Chars("12345678")));
        AssertRefused(writer, w => w.Append("12345678"u8));

        // The next piece starts where the refused one did; an exact fit (6 bytes and the NUL fill the buffer) is kept.
        writer.Append("xyz"u8);
        writer.Append(123);
        Assert.True(writer.TryEndPiece(out ReadOnlySpan<byte> kept));
        Assert.Equal("xyz123", Encoding.UTF8.GetString(kept));
        Assert.Equal(16, writer.Length);

        // A full buffer refuses even an empty piece, which needs its NUL.
        Assert.False(writer.TryEndPiece(out _));
        Assert.Equal(16, writer.Length);
    }

    [Fact]
    public void PieceThatDoesNotFit_MultiByteTextIsRefusedWhole()
    {
        // "aé" is 3 bytes; with its NUL it needs 4 of the 3 free.
        var writer = new Utf8TextWriter(3);

        writer.Append(Chars("aé"));

        Assert.False(writer.TryEndPiece(out _));
        Assert.Equal(0, writer.Length);
    }

    [Fact]
    public void Reset_StartsEmpty()
    {
        var writer = new Utf8TextWriter(8);
        writer.Append("abcde"u8);
        Assert.True(writer.TryEndPiece(out _));
        writer.Append("zz"u8);

        writer.Reset();

        Assert.Equal(0, writer.Length);

        // The whole buffer is free again, and an overflowed piece left open doesn't carry over.
        writer.Append("abcdefgh"u8);
        writer.Reset();
        writer.Append("1234567"u8);
        Assert.True(writer.TryEndPiece(out ReadOnlySpan<byte> piece));
        Assert.Equal("1234567", Encoding.UTF8.GetString(piece));
    }

    [Fact]
    public void Constructor_CapacityBelowOne_Throws()
    {
        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8TextWriter(0));

        Assert.Equal("capacity", e.ParamName);
        Assert.Equal(1, new Utf8TextWriter(1).Capacity);
    }

    // A string, so the call binds to the string overload under test rather than the analyzer's preferred UTF-8 literal.
    private static string Chars(string text) => text;

    private static void AssertRefused(Utf8TextWriter writer, Action<Utf8TextWriter> append)
    {
        int length = writer.Length;
        append(writer);
        Assert.False(writer.TryEndPiece(out _));
        Assert.Equal(length, writer.Length);
    }

    private static unsafe byte ReadPastEnd(ReadOnlySpan<byte> piece)
    {
        fixed (byte* start = &System.Runtime.InteropServices.MemoryMarshal.GetReference(piece))
        {
            return start[piece.Length];
        }
    }

    private static void Append(Utf8TextWriter writer, string kind, object value)
    {
        switch (kind)
        {
            case "double":
                writer.Append((double)value);
                break;
            case "long":
                writer.Append((long)value);
                break;
            default:
                writer.Append((int)value);
                break;
        }
    }
}
