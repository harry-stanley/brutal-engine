using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class AssetPackHeaderTests
{
    private const string PackName = "game.bepack";

    private const string Version2Message =
        "game.bepack: pack format 2 is newer than this runtime reads (1); update the engine or re-cook with its cooker";

    // Every field at a valid, distinct, non-zero value, so a check that reads the wrong offset sees the wrong value.
    // FileLength and the counts are checked with the table of contents, not with the header.
    private static PackHeaderFields Typical => new()
    {
        FileLength = 0x0102_0304_0506,
        EntryCount = 3,
        DependencyCount = 7,
        PathTableLength = 9,
        TocCrc32 = 0x1234_5678,
        DataStart = 0x0102_0304_0500,
    };

    // Every header failure Open reports, by name, for the disposal theory.
    public static TheoryData<string> Failures =>
    [
        "Unseekable", "Empty", "Length63", "Magic0", "Magic7", "Version0", "Version2", "Flags", "Reserved48",
        "Reserved59", "HeaderCrc",
    ];

    [Theory]
    [InlineData(0u)]
    [InlineData(3u)]
    [InlineData(1_048_576u)]
    public void Open_ValidHeader_ReportsNameAndEntryCount(uint entryCount)
    {
        using var stream = new TrackingStream(ReferencePackWriter.Header(Typical with { EntryCount = entryCount }));

        using AssetPack pack = AssetPack.Open(stream, PackName).Value;

        Assert.Equal(PackName, pack.Name);
        Assert.Equal((int)entryCount, pack.EntryCount);
        Assert.Equal(0, stream.DisposeCount);
    }

    [Fact]
    public void Open_UnseekableStream_Unsupported()
    {
        var stream = new TrackingStream(ReferencePackWriter.Header(Typical), canSeek: false);

        Result<AssetPack> result = AssetPack.Open(stream, PackName);

        AssertFailure(result, ErrorKind.Unsupported, "game.bepack: the stream can't seek; a pack is read with seeks");
        Assert.Equal(1, stream.DisposeCount);
    }

    [Fact]
    public void Open_63Bytes_InvalidData()
    {
        var stream = new TrackingStream(ReferencePackWriter.Header(Typical)[..63]);

        Result<AssetPack> result = AssetPack.Open(stream, PackName);

        AssertFailure(result, ErrorKind.InvalidData, "game.bepack: length 63, shorter than the 64-byte header");
    }

    [Fact]
    public void Open_EmptyStream_InvalidData()
    {
        var stream = new TrackingStream([]);

        Result<AssetPack> result = AssetPack.Open(stream, PackName);

        AssertFailure(result, ErrorKind.InvalidData, "game.bepack: length 0, shorter than the 64-byte header");
    }

    [Fact]
    public void Open_64BytesValid_Opens()
    {
        byte[] bytes = ReferencePackWriter.Header(Typical);
        Assert.Equal(64, bytes.Length);
        using var stream = new TrackingStream(bytes);

        using AssetPack pack = AssetPack.Open(stream, PackName).Value;

        Assert.Equal(3, pack.EntryCount);
    }

    [Fact]
    public void Open_LongerThanHeader_Opens()
    {
        byte[] bytes = new byte[200];
        ReferencePackWriter.Header(Typical).CopyTo(bytes, 0);
        using var stream = new TrackingStream(bytes);

        using AssetPack pack = AssetPack.Open(stream, PackName).Value;

        Assert.Equal(3, pack.EntryCount);
    }

    [Fact]
    public void Open_StreamNotAtStart_ReadsFromStart()
    {
        byte[] bytes = new byte[100];
        ReferencePackWriter.Header(Typical).CopyTo(bytes, 0);
        using var stream = new TrackingStream(bytes);
        stream.Position = 40;

        using AssetPack pack = AssetPack.Open(stream, PackName).Value;

        Assert.Equal(3, pack.EntryCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Open_MagicByteWrong_InvalidData(int index)
    {
        byte[] header = ReferencePackWriter.Header(Typical);
        byte expected = header[index];
        header[index] ^= 0x20;
        ReferencePackWriter.UpdateHeaderCrc(header);

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(
            result,
            ErrorKind.InvalidData,
            Text($"game.bepack: Magic byte {index} is 0x{expected ^ 0x20:x2}, expected 0x{expected:x2}"));
    }

    [Fact]
    public void Open_Version0_InvalidData()
    {
        byte[] header = ReferencePackWriter.Header(Typical with { FormatVersion = 0 });

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(result, ErrorKind.InvalidData, "game.bepack: FormatVersion 0");
    }

    [Fact]
    public void Open_Version2_UnsupportedWithMessage()
    {
        byte[] header = ReferencePackWriter.Header(Typical with { FormatVersion = 2 });

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(result, ErrorKind.Unsupported, Version2Message);
    }

    [Fact]
    public void Open_VersionMaxValue_Unsupported()
    {
        // The field is unsigned: 0xFFFFFFFF is a version far above 1, not -1.
        byte[] header = ReferencePackWriter.Header(Typical with { FormatVersion = uint.MaxValue });

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(
            result,
            ErrorKind.Unsupported,
            "game.bepack: pack format 4294967295 is newer than this runtime reads (1); update the engine or re-cook with its cooker");
    }

    [Fact]
    public void Open_Version1_Opens()
    {
        byte[] header = ReferencePackWriter.Header(Typical with { FormatVersion = 1 });
        using var stream = new TrackingStream(header);

        using AssetPack pack = AssetPack.Open(stream, PackName).Value;

        Assert.Equal(PackName, pack.Name);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(0x8000_0000u)]
    public void Open_FlagsNonZero_InvalidData(uint flags)
    {
        byte[] header = ReferencePackWriter.Header(Typical with { Flags = flags });

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(result, ErrorKind.InvalidData, Text($"game.bepack: Flags 0x{flags:x8}, expected 0"));
    }

    [Theory]
    [InlineData(48)]
    [InlineData(49)]
    [InlineData(50)]
    [InlineData(51)]
    [InlineData(52)]
    [InlineData(53)]
    [InlineData(54)]
    [InlineData(55)]
    [InlineData(56)]
    [InlineData(57)]
    [InlineData(58)]
    [InlineData(59)]
    public void Open_ReservedByteNonZero_InvalidData(int index)
    {
        byte[] header = ReferencePackWriter.Header(Typical);
        header[index] = (byte)(index == 59 ? 0x80 : 0x01);
        ReferencePackWriter.UpdateHeaderCrc(header);

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(
            result,
            ErrorKind.InvalidData,
            Text($"game.bepack: reserved byte {index} is 0x{header[index]:x2}, expected 0"));
    }

    [Theory]
    [InlineData(60)] // The stored CRC itself.
    [InlineData(63)]
    [InlineData(16)] // FileLength, a field no other header check reads.
    [InlineData(0)] // The first byte the CRC covers (a magic byte, made valid again below).
    public void Open_HeaderCrcWrong_InvalidData(int index)
    {
        byte[] header = ReferencePackWriter.Header(Typical);
        if (index == 0)
        {
            // Change byte 0 and the CRC, then restore byte 0: the CRC was computed over a different first byte.
            header[0] ^= 0x01;
            ReferencePackWriter.UpdateHeaderCrc(header);
            header[0] ^= 0x01;
        }
        else
        {
            header[index] ^= 0x01;
        }

        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(60));
        uint computed = ReferencePackWriter.BitwiseCrc32(header.AsSpan(0, 60));

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(
            result,
            ErrorKind.InvalidData,
            Text($"game.bepack: HeaderCrc32 0x{stored:x8}, expected 0x{computed:x8}"));
    }

    [Fact]
    public void Open_UnseekableAndShort_ReportsUnseekable()
    {
        Result<AssetPack> result = AssetPack.Open(new TrackingStream(new byte[10], canSeek: false), PackName);

        AssertFailure(result, ErrorKind.Unsupported, "game.bepack: the stream can't seek; a pack is read with seeks");
    }

    [Fact]
    public void Open_MagicAndVersionWrong_ReportsMagic()
    {
        byte[] header = ReferencePackWriter.Header(Typical with { FormatVersion = 0 });
        header[3] = 0x00;
        ReferencePackWriter.UpdateHeaderCrc(header);

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(result, ErrorKind.InvalidData, "game.bepack: Magic byte 3 is 0x00, expected 0x50");
    }

    [Fact]
    public void Open_VersionAndCrcWrong_ReportsVersion()
    {
        byte[] header = ReferencePackWriter.Header(Typical with { FormatVersion = 2 });
        header[60] ^= 0x01;

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(result, ErrorKind.Unsupported, Version2Message);
    }

    [Fact]
    public void Open_Version0AndCrcWrong_ReportsVersion()
    {
        byte[] header = ReferencePackWriter.Header(Typical with { FormatVersion = 0 });
        header[60] ^= 0x01;

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(result, ErrorKind.InvalidData, "game.bepack: FormatVersion 0");
    }

    [Fact]
    public void Open_CrcAndFlagsWrong_ReportsCrc()
    {
        byte[] header = ReferencePackWriter.Header(Typical with { Flags = 1 });
        header[60] ^= 0x01;
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(60));
        uint computed = ReferencePackWriter.BitwiseCrc32(header.AsSpan(0, 60));

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(
            result,
            ErrorKind.InvalidData,
            Text($"game.bepack: HeaderCrc32 0x{stored:x8}, expected 0x{computed:x8}"));
    }

    [Fact]
    public void Open_FlagsAndReservedWrong_ReportsFlags()
    {
        byte[] header = ReferencePackWriter.Header(Typical with { Flags = 1 });
        header[48] = 0x01;
        ReferencePackWriter.UpdateHeaderCrc(header);

        Result<AssetPack> result = AssetPack.Open(new TrackingStream(header), PackName);

        AssertFailure(result, ErrorKind.InvalidData, "game.bepack: Flags 0x00000001, expected 0");
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void Open_AnyFailure_DisposesStream(string failure)
    {
        TrackingStream stream = CreateFailure(failure);

        Result<AssetPack> result = AssetPack.Open(stream, PackName);

        Assert.True(result.IsFailure, failure);
        Assert.Equal(1, stream.DisposeCount);
    }

    [Fact]
    public void Open_ReadThrows_RethrowsAndDisposesStream()
    {
        var stream = new TrackingStream(ReferencePackWriter.Header(Typical), failReads: true);

        IOException exception = Assert.Throws<IOException>(() => AssetPack.Open(stream, PackName));

        Assert.Equal("Injected read failure.", exception.Message);
        Assert.Equal(1, stream.DisposeCount);
    }

    [Fact]
    public void Open_NullStream_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => AssetPack.Open(null!, PackName));

        Assert.Equal("stream", exception.ParamName);
    }

    [Fact]
    public void Open_NullName_ThrowsAndDisposesStream()
    {
        var stream = new TrackingStream(ReferencePackWriter.Header(Typical));

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => AssetPack.Open(stream, null!));

        Assert.Equal("name", exception.ParamName);
        Assert.Equal(1, stream.DisposeCount);
    }

    [Fact]
    public void Open_Vfs_ValidPack_Opens()
    {
        VirtualFileSystem files = CreateFiles(ReferencePackWriter.Header(Typical));

        using AssetPack pack = AssetPack.Open(files, VfsPath.Parse("res://packs/game.bepack")).Value;

        Assert.Equal("res://packs/game.bepack", pack.Name);
        Assert.Equal(3, pack.EntryCount);
    }

    [Fact]
    public void Open_Vfs_MissingFile_ReturnsVfsKind()
    {
        VirtualFileSystem files = CreateFiles(ReferencePackWriter.Header(Typical));
        var path = VfsPath.Parse("res://packs/missing.bepack");
        EngineError expected = files.OpenRead(path).Error;

        Result<AssetPack> result = AssetPack.Open(files, path);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.NotFound, result.Error.Kind);
        Assert.Equal(expected, result.Error);
    }

    [Fact]
    public void Open_Vfs_InvalidHeader_NamesPath()
    {
        VirtualFileSystem files = CreateFiles(ReferencePackWriter.Header(Typical with { FormatVersion = 0 }));

        Result<AssetPack> result = AssetPack.Open(files, VfsPath.Parse("res://packs/game.bepack"));

        AssertFailure(result, ErrorKind.InvalidData, "res://packs/game.bepack: FormatVersion 0");
    }

    [Fact]
    public void Open_Vfs_NullFiles_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(
            () => AssetPack.Open(null!, VfsPath.Parse("res://packs/game.bepack")));

        Assert.Equal("files", exception.ParamName);
    }

    [Fact]
    public void Open_Vfs_DefaultPath_Throws()
    {
        VirtualFileSystem files = CreateFiles(ReferencePackWriter.Header(Typical));

        _ = Assert.Throws<ArgumentException>(() => AssetPack.Open(files, default));
    }

    [Fact]
    public void Dispose_Twice_ClosesOnce()
    {
        var stream = new TrackingStream(ReferencePackWriter.Header(Typical));
        AssetPack pack = AssetPack.Open(stream, PackName).Value;
        Assert.Equal(0, stream.DisposeCount);

        pack.Dispose();
        Assert.Equal(1, stream.DisposeCount);
        Assert.False(stream.CanRead);

        pack.Dispose();
        Assert.Equal(1, stream.DisposeCount);
    }

    private static TrackingStream CreateFailure(string failure)
    {
        byte[] header = ReferencePackWriter.Header(Typical);
        switch (failure)
        {
            case "Unseekable":
                return new TrackingStream(header, canSeek: false);
            case "Empty":
                return new TrackingStream([]);
            case "Length63":
                return new TrackingStream(header[..63]);
            case "Magic0":
                header[0] = 0x88;
                break;
            case "Magic7":
                header[7] = 0x1B;
                break;
            case "Version0":
                header = ReferencePackWriter.Header(Typical with { FormatVersion = 0 });
                break;
            case "Version2":
                header = ReferencePackWriter.Header(Typical with { FormatVersion = 2 });
                break;
            case "Flags":
                header = ReferencePackWriter.Header(Typical with { Flags = 1 });
                break;
            case "Reserved48":
                header[48] = 1;
                break;
            case "Reserved59":
                header[59] = 1;
                break;
            case "HeaderCrc":
                header[60] ^= 1;
                return new TrackingStream(header);
            default:
                throw new ArgumentOutOfRangeException(nameof(failure), failure, "Unknown failure case.");
        }

        ReferencePackWriter.UpdateHeaderCrc(header);
        return new TrackingStream(header);
    }

    private static VirtualFileSystem CreateFiles(byte[] packBytes)
    {
        var res = new InMemoryFileSystem();
        res.WriteAllBytes("packs/game.bepack", packBytes).ThrowIfFailed();
        var files = new VirtualFileSystem();
        files.Mount("res", res);
        return files;
    }

    private static void AssertFailure(Result<AssetPack> result, ErrorKind kind, string message)
    {
        Assert.True(result.IsFailure, "Expected the pack to fail to open.");
        Assert.Equal(kind, result.Error.Kind);
        Assert.Equal(message, result.Error.Message);
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
