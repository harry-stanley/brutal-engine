using System;
using System.IO;
using System.Linq;
using System.Text;

namespace BrutalEngine.Assets.Tests.Packs;

/// <summary>The packs the reader rows share, written by <see cref="PackWriter"/>.</summary>
internal static class TestPacks
{
    public const string FirstId = "11111111-2222-4333-8444-555555555555";
    public const string SecondId = "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee";
    public const string ThirdId = "cccccccc-dddd-4eee-8fff-000000000000";

    /// <summary>The first byte after the typical pack's path table: 64 + 3 x 64 + 2 x 16 + 33.</summary>
    public const int TypicalTocEnd = 321;

    /// <summary>The typical pack's <c>DataStart</c>, after 15 padding bytes (the most there can be).</summary>
    public const int TypicalDataStart = 336;

    /// <summary>
    /// The design note's worked example (docs/design/assets.md, section 6, "A worked example"): two entries, the second
    /// raw Deflate and depending on the first.
    /// </summary>
    public static PackEntry[] WorkedExample =>
    [
        new(FirstId, "BLOB", "Hello, pack!"u8.ToArray()) { Path = "hello.txt" },
        new(SecondId, "BLOB", Enumerable.Repeat((byte)'A', 32).ToArray())
        {
            Compression = PackCompression.Deflate,
            Dependencies = [FirstId],
            Path = "greet/b.bin",
        },
    ];

    /// <summary>
    /// Three entries, given out of id order, one per compression; two dependency ids (given out of order) and 33 path
    /// bytes, so the table of contents ends at <see cref="TypicalTocEnd"/> and every header field is distinct and non-zero.
    /// </summary>
    public static PackEntry[] Typical =>
    [
        new(ThirdId, "TEXT", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("level one, row ", 7))))
        {
            Compression = PackCompression.Brotli,
            Dependencies = [SecondId, FirstId],
            Path = "levels/01.map",
        },
        new(FirstId, "BLOB", "Hello, pack!"u8.ToArray()) { Path = "hello.txt" },
        new(SecondId, "BLOB", Enumerable.Repeat((byte)'B', 40).ToArray())
        {
            Compression = PackCompression.Deflate,
            Path = "greet/b.bin",
        },
    ];

    /// <summary>Reads the committed worked-example pack, <c>Packs/Fixtures/worked-example.bepack</c>.</summary>
    public static byte[] WorkedExampleFixture() =>
        File.ReadAllBytes(
            Path.Combine(RepositoryRoot(), "tests", "BrutalEngine.Assets.Tests", "Packs", "Fixtures", "worked-example.bepack"));

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BrutalEngine.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("BrutalEngine.slnx not found above " + AppContext.BaseDirectory);
    }
}
