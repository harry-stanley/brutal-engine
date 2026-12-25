using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Text.Unicode;
using Xunit;

namespace BrutalEngine.Text.Tests.Unicode;

/// <summary>
/// The line-break data made from the Unicode files (docs/design/text.md, section 6, "The UAX #14 subset").
/// </summary>
public sealed class LineBreakTableTests
{
    private const string Notice = "LICENSES/UNICODE-THIRD-PARTY-NOTICES.txt";

    // Of https://www.unicode.org/license.txt as downloaded on 2026-12-24 (1,995 bytes, LF line ends).
    private const string LicenceSha256 = "e7a93b009565cfce55919a381437ac4db883e9da2126fa28b91d12732bc53d96";

    // Where the parts of the file start, from the design note.
    private const int CrcOffset = 12;
    private const int NumbersOffset = 16;
    private const int BlocksOffset = NumbersOffset + 8_704;
    private const int FileLength = 36_240;

    // The unassigned code points that LineBreak.txt lists as ID and as PR, read from the Unicode files.
    private const string UnassignedIdeographic =
        "FA6E-FA6F FADA-FAFF 1F02C-1F02F 1F094-1F09F 1F0AF-1F0B0 1F0C0-1F0C0 1F0D0-1F0D0 1F0F6-1F0FF 1F1AF-1F1E5 1F203-1F20F " +
        "1F23C-1F23F 1F249-1F24F 1F252-1F25F 1F266-1F2FF 1F6DA-1F6DB 1F6ED-1F6EF 1F6FD-1F6FF 1F7DC-1F7DF 1F7EC-1F7EF 1FA58-1FA5F " +
        "1FA6E-1FA6F 1FA7D-1FA7F 1FAC7-1FAC7 1FAC9-1FACB 1FADE-1FADE 1FAEC-1FAEE 1FAFB-1FAFF 1FC00-1FFFD 2A6E0-2A6FF 2B81F-2B81F " +
        "2CEAE-2CEAF 2EBE1-2EBEF 2EE5E-2F7FF 2FA1E-2FFFD 3134B-3134F 3347A-3CFFF 3FC40-3FFFD";

    private const string UnassignedCurrency = "20C5-20CF";
    private const string SurrogatesAndPrivate = "D800-DFFF E000-F8FF F0000-FFFFD 100000-10FFFD";

    // Chosen by hand. The comments are the Line_Break, General_Category and East_Asian_Width values of the character in
    // the Unicode files, and whether it's Extended_Pictographic. The expected values follow from them and the note's rules.
    [Theory]
    [InlineData(0x0000, "Cm", false, false)] // CM Cc N
    [InlineData(0x0009, "Ba", false, false)] // BA Cc N
    [InlineData(0x000A, "Lf", false, false)] // LF Cc N
    [InlineData(0x000B, "Bk", false, false)] // BK Cc N
    [InlineData(0x000D, "Cr", false, false)] // CR Cc N
    [InlineData(0x0020, "Sp", false, false)] // SP Zs Na
    [InlineData(0x0021, "Ex", false, false)] // EX Po Na
    [InlineData(0x0022, "Qu", false, false)] // QU Po Na
    [InlineData(0x0024, "Pr", false, false)] // PR Sc Na
    [InlineData(0x0025, "Po", false, false)] // PO Po Na
    [InlineData(0x0028, "Op", false, false)] // OP Ps Na
    [InlineData(0x0029, "Cp", false, false)] // CP Pe Na
    [InlineData(0x002C, "Is", false, false)] // IS Po Na
    [InlineData(0x002D, "Hy", false, false)] // HY Pd Na
    [InlineData(0x002F, "Sy", false, false)] // SY Po Na
    [InlineData(0x0030, "Nu", false, false)] // NU Nd Na
    [InlineData(0x0041, "Al", false, false)] // AL Lu Na
    [InlineData(0x007C, "Ba", false, false)] // BA Sm Na
    [InlineData(0x007D, "Cl", false, false)] // CL Pe Na
    [InlineData(0x007F, "Cm", false, false)] // CM Cc N
    [InlineData(0x0080, "Cm", false, false)] // CM Cc N
    [InlineData(0x0085, "Nl", false, false)] // NL Cc N
    [InlineData(0x00A0, "Gl", false, false)] // GL Zs N
    [InlineData(0x00A7, "Al", false, false)] // AI Po A
    [InlineData(0x00AB, "QuInitial", false, false)] // QU Pi N
    [InlineData(0x00AD, "Hh", false, false)] // HH Cf A
    [InlineData(0x00B4, "Bb", false, false)] // BB Sk A
    [InlineData(0x00BB, "QuFinal", false, false)] // QU Pf N
    [InlineData(0x0300, "Cm", false, false)] // CM Mn A
    [InlineData(0x0378, "Al", false, false)] // XX Cn N
    [InlineData(0x05D0, "Hl", false, false)] // HL Lo N
    [InlineData(0x0E01, "Al", false, false)] // SA Lo N
    [InlineData(0x0E31, "Cm", false, false)] // SA Mn N
    [InlineData(0x102B, "Cm", false, false)] // SA Mc N
    [InlineData(0x1100, "Jl", true, false)] // JL Lo W
    [InlineData(0x1160, "Jv", false, false)] // JV Lo N
    [InlineData(0x11A8, "Jt", false, false)] // JT Lo N
    [InlineData(0x1B05, "Al", false, false)] // AK Lo N
    [InlineData(0x1B44, "Cm", false, false)] // VI Mc N
    [InlineData(0x1B50, "Al", false, false)] // AS Nd N
    [InlineData(0x1BF2, "Cm", false, false)] // VF Mc N
    [InlineData(0x200B, "Zw", false, false)] // ZW Cf N
    [InlineData(0x200D, "Zwj", false, false)] // ZWJ Cf N
    [InlineData(0x2010, "Hh", false, false)] // HH Pd A
    [InlineData(0x2014, "B2", false, false)] // B2 Pd A
    [InlineData(0x2018, "QuInitial", false, false)] // QU Pi A
    [InlineData(0x2019, "QuFinal", false, false)] // QU Pf A
    [InlineData(0x2026, "In", false, false)] // IN Po A
    [InlineData(0x2028, "Bk", false, false)] // BK Zl N
    [InlineData(0x2060, "Wj", false, false)] // WJ Cf N
    [InlineData(0x20A9, "Pr", true, false)] // PR Sc H
    [InlineData(0x20CF, "Pr", false, false)] // PR Cn N
    [InlineData(0x261D, "Eb", false, false)] // EB So N pictographic
    [InlineData(0x275B, "Qu", false, false)] // QU So N
    [InlineData(0x3001, "Cl", true, false)] // CL Po W
    [InlineData(0x3005, "Ns", true, false)] // NS Lm W
    [InlineData(0x3008, "Op", true, false)] // OP Ps W
    [InlineData(0x3041, "Ns", true, false)] // CJ Lo W
    [InlineData(0x4E00, "Id", true, false)] // ID Lo W
    [InlineData(0xAC00, "H2", true, false)] // H2 Lo W
    [InlineData(0xAC01, "H3", true, false)] // H3 Lo W
    [InlineData(0xD7FF, "Al", false, false)] // XX Cn N
    [InlineData(0xD800, "Al", false, false)] // SG Cs N
    [InlineData(0xDFFF, "Al", false, false)] // SG Cs N
    [InlineData(0xE000, "Al", false, false)] // XX Co A
    [InlineData(0xFEFF, "Wj", false, false)] // WJ Cf N
    [InlineData(0xFF01, "Ex", true, false)] // EX Po F
    [InlineData(0xFF62, "Op", true, false)] // OP Ps H
    [InlineData(0xFF71, "Id", true, false)] // ID Lo H
    [InlineData(0xFFFC, "Cb", false, false)] // CB So N
    [InlineData(0x11003, "Al", false, false)] // AP Lo N
    [InlineData(0x11046, "Cm", false, false)] // VI Mn N
    [InlineData(0x1D7CE, "Nu", false, false)] // NU Nd N
    [InlineData(0x1F02C, "Id", false, true)] // ID Cn N pictographic
    [InlineData(0x1F1E6, "Ri", false, false)] // RI So N
    [InlineData(0x1F3FB, "Em", true, false)] // EM Sk W
    [InlineData(0x1F466, "Eb", true, false)] // EB So W pictographic
    [InlineData(0x1F600, "Id", true, false)] // ID So W pictographic
    [InlineData(0x1F8FF, "Al", false, true)] // XX Cn N pictographic
    [InlineData(0x1FFFD, "Id", false, true)] // ID Cn N pictographic
    [InlineData(0x1FFFE, "Al", false, false)] // XX Cn N
    [InlineData(0x20000, "Id", true, false)] // ID Lo W
    [InlineData(0x2FFFD, "Id", true, false)] // ID Cn W
    [InlineData(0xE0100, "Cm", false, false)] // CM Mn A
    [InlineData(0xF0000, "Al", false, false)] // XX Co A
    [InlineData(0x10FFFF, "Al", false, false)] // XX Cn N
    public void KnownCharacters_HaveTheirClass(int codePoint, string expected, bool isEastAsian, bool isUnassignedPictographic)
    {
        using LineBreakTable table = Load(FileBytes());

        LineBreakProperties properties = table.Get(codePoint);

        Assert.Equal(expected, properties.Class.ToString());
        Assert.Equal(isEastAsian, properties.IsEastAsian);
        Assert.Equal(isUnassignedPictographic, properties.IsUnassignedPictographic);
    }

    [Fact]
    public void EveryCodePoint_HasAClass()
    {
        using LineBreakTable table = Load(FileBytes());

        byte[] values = new byte[0x110000];
        for (int point = 0; point < values.Length; point++)
        {
            values[point] = table.Get(point).Value;
        }

        // The 41 classes and no other value.
        Assert.Equal(Enum.GetValues<LineBreakClass>(), values.Select(value => new LineBreakProperties(value).Class).Distinct().Order());
        Assert.Equal(41, Enum.GetValues<LineBreakClass>().Length);

        Assert.Equal(46_178, CountOfClass(values, UnassignedIdeographic, LineBreakClass.Id));
        Assert.Equal(11, CountOfClass(values, UnassignedCurrency, LineBreakClass.Pr));
        Assert.Equal(139_516, CountOfClass(values, SurrogatesAndPrivate, LineBreakClass.Al));

        // Every value, the other unassigned code points included, is what a second reader got from the Unicode files:
        // this is the CRC-32 of its 1,114,112 bytes. A new Unicode version changes it.
        Assert.Equal(0xBA43_A158, Crc32(values));
    }

    // One byte changed in each part of the file, or the file cut or filled up to a length. The CRCs come from Python's zlib.
    [Theory]
    [InlineData(0, 0x01, FileLength, "magic 0x43454C42, expected 0x42454C42 (BELB)")]
    [InlineData(3, 0x01, FileLength, "magic 0x42454C43, expected 0x42454C42 (BELB)")]
    [InlineData(4, 0x03, FileLength, "format 2, expected 1")]
    [InlineData(4, 0x01, FileLength, "format 0, expected 1")]
    [InlineData(5, 0x01, FileLength, "format 257, expected 1")]
    [InlineData(9, 0x01, FileLength, "byte 1 behind the Unicode version, expected 0")]
    [InlineData(9, 0x80, FileLength, "byte 128 behind the Unicode version, expected 0")]
    [InlineData(10, 0x01, FileLength, "length 36240, expected 36112 for a block count of 214")]
    [InlineData(11, 0x01, FileLength, "length 36240, expected 69008 for a block count of 471")]
    [InlineData(CrcOffset, 0x01, FileLength, "CRC-32 0xE4CE83AF, expected 0xE4CE83AE")]
    [InlineData(CrcOffset + 3, 0x01, FileLength, "CRC-32 0xE4CE83AF, expected 0xE5CE83AF")]
    [InlineData(NumbersOffset, 0x01, FileLength, "CRC-32 0xD22A44A2, expected 0xE4CE83AF")]
    [InlineData(BlocksOffset - 1, 0x01, FileLength, "CRC-32 0xF0A3E362, expected 0xE4CE83AF")]
    [InlineData(BlocksOffset, 0x01, FileLength, "CRC-32 0x88F201B3, expected 0xE4CE83AF")]
    [InlineData(FileLength - 1, 0x01, FileLength, "CRC-32 0x93C9B339, expected 0xE4CE83AF")]
    [InlineData(0, 0x00, FileLength - 1, "length 36239, expected 36240 for a block count of 215")]
    [InlineData(0, 0x00, FileLength + 1, "length 36241, expected 36240 for a block count of 215")]
    [InlineData(0, 0x00, NumbersOffset, "length 16, expected 36240 for a block count of 215")]
    [InlineData(0, 0x00, NumbersOffset - 1, "length 15, expected at least the header's 16")]
    [InlineData(0, 0x00, 0, "length 0, expected at least the header's 16")]
    public void BrokenTable_IsRefused(int offset, byte change, int length, string problem)
    {
        byte[] file = FileBytes();
        Assert.Equal(FileLength, file.Length);
        file[offset] ^= change;
        Array.Resize(ref file, length);

        AssertRefused(new MemoryStream(file), problem);
    }

    // With a right CRC, as a mistake in the generator would leave it. Get would read behind the memory.
    [Theory]
    [InlineData(0, 215, "block number 215 for U+0000, expected one below the block count, 215")]
    [InlineData(8_703, 215, "block number 215 for U+10FF80, expected one below the block count, 215")]
    [InlineData(300, 255, "block number 255 for U+9600, expected one below the block count, 215")]
    public void BlockNumberOfNoBlock_IsRefused(int place, byte number, string problem)
    {
        byte[] file = FileBytes();
        file[NumbersOffset + place] = number;

        AssertRefused(new MemoryStream(WithRightCrc(file)), problem);
    }

    // One bit changed at two places, for each two checks that follow each other. The number at 7,171 becomes 215.
    [Theory]
    [InlineData(0, 4, NumbersOffset - 1, "length 15, expected at least the header's 16")]
    [InlineData(0, 4, FileLength, "magic 0x43454C42, expected 0x42454C42 (BELB)")]
    [InlineData(4, 9, FileLength, "format 0, expected 1")]
    [InlineData(9, CrcOffset, FileLength - 1, "byte 1 behind the Unicode version, expected 0")]
    [InlineData(CrcOffset, NumbersOffset, FileLength - 1, "length 36239, expected 36240 for a block count of 215")]
    [InlineData(CrcOffset, NumbersOffset + 7_171, FileLength, "CRC-32 0x72E281B8, expected 0xE4CE83AE")]
    public void TwoFaults_TheFirstIsNamed(int first, int second, int length, string problem)
    {
        byte[] file = FileBytes();
        file[first] ^= 1;
        file[second] ^= 1;

        AssertRefused(new MemoryStream(file, 0, length), problem);
    }

    [Fact]
    public void MissingFile_IsRefused() => AssertRefused(null, "the Text assembly doesn't hold the file");

    // Neither the last block's number nor another Unicode version is a fault.
    [Fact]
    public void LastBlockAndAnotherVersion_AreAccepted()
    {
        byte[] file = FileBytes();
        file[6] = 19;
        file[NumbersOffset + 8_703] = 214;
        file[^128] = 1;
        file[^1] = 40;

        using LineBreakTable table = Load(WithRightCrc(file));

        Assert.Equal((1, 40), (table.Get(0x10FF80).Value, table.Get(0x10FFFF).Value));
    }

    // 256 blocks need the second byte of the count, and the last of them the largest number a byte holds.
    [Fact]
    public void LargestTable_IsRead()
    {
        byte[] file = new byte[BlocksOffset + (256 * 128)];
        FileBytes().AsSpan(0, NumbersOffset).CopyTo(file);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(10), 256);
        file[NumbersOffset + 1] = 255;
        file[^128] = 1;
        file[^1] = 40;

        using LineBreakTable table = Load(WithRightCrc(file));

        Assert.Equal((0, 1), (table.Get(0x7F).Value, table.Get(0x80).Value));
        Assert.Equal((40, 0), (table.Get(0xFF).Value, table.Get(0x100).Value));
    }

    [Fact]
    public void Load_MakesNoManagedCopyOfTheFile()
    {
        byte[] file = FileBytes();
        Load(file).Dispose();

        long before = GC.GetAllocatedBytesForCurrentThread();
        LineBreakTable table = Load(file);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        table.Dispose();

        Assert.InRange(allocated, 1, 1_000);
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        using LineBreakTable table = Load(FileBytes());
        _ = BytesAllocatedByLookups(table);

        Assert.Equal(0, BytesAllocatedByLookups(table));
    }

    // NOTICE.txt is BRUTAL's own: a game ships it as BRUTAL's notice, so the Unicode licence has a file of its own.
    [Fact]
    public async Task Notice_IsPackedAndUnchanged()
    {
        // Packs the already built project into a fresh temporary directory, as RuntimePropsTests does: nothing is built
        // or written under the repository.
        string root = RepositoryRoot();
        string output = Path.Combine(Path.GetTempPath(), "BrutalEngine.Text.Tests", "pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        try
        {
            await PackTextAsync(root, output);
            using ZipArchive package = ZipFile.OpenRead(Assert.Single(Directory.GetFiles(output, "BrutalEngine.Text.*.nupkg")));

            byte[] notice = ReadEntry(package, Notice);
            int licence = Array.IndexOf(notice, (byte)'\n') + 1;
            Assert.StartsWith("LineBreak.bin, ", System.Text.Encoding.UTF8.GetString(notice, 0, licence), StringComparison.Ordinal);
            Assert.Equal(LicenceSha256, Convert.ToHexStringLower(SHA256.HashData(notice.AsSpan(licence))));

            byte[] brutalNotice = ReadEntry(package, "NOTICE.txt");
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(root, "NOTICE.txt"), TestContext.Current.CancellationToken), brutalNotice);
            Assert.DoesNotContain("Unicode", System.Text.Encoding.UTF8.GetString(brutalNotice), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }

        // What the notice's first line says of the file.
        Assert.NotNull(typeof(TextSystem).Assembly.GetManifestResourceInfo("BrutalEngine.Text.Unicode.LineBreak.bin"));
    }

    /// <summary>The table's file as the Text assembly holds it.</summary>
    internal static byte[] FileBytes()
    {
        using Stream file = LineBreakTable.OpenFile()!;
        byte[] bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static LineBreakTable Load(byte[] file) => LineBreakTable.Load(new HeapAllocator(), new MemoryStream(file)).Value;

    private static void AssertRefused(Stream? file, string problem)
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(LineBreakTableTests));

        Result<LineBreakTable> result = LineBreakTable.Load(allocator, file);
        result.GetValueOrDefault(null!)?.Dispose();

        Assert.True(result.IsFailure);
        Assert.Equal(new EngineError(ErrorKind.InvalidData, $"LineBreak.bin: {problem}."), result.Error);
        allocator.ThrowIfLeaks();
    }

    private static byte[] WithRightCrc(byte[] file)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(CrcOffset), Crc32(file.AsSpan(NumbersOffset)));
        return file;
    }

    // Bit by bit, unlike the code under test.
    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB8_8320 : crc >> 1;
            }
        }

        return ~crc;
    }

    // Fails unless every code point of the ranges has the class; returns how many there are.
    private static int CountOfClass(byte[] values, string ranges, LineBreakClass expected)
    {
        int count = 0;
        foreach (string range in ranges.Split(' '))
        {
            int[] ends = [.. range.Split('-').Select(end => int.Parse(end, NumberStyles.HexNumber, CultureInfo.InvariantCulture))];
            for (int point = ends[0]; point <= ends[1]; point++, count++)
            {
                Assert.Equal(expected, new LineBreakProperties(values[point]).Class);
            }
        }

        return count;
    }

    private static long BytesAllocatedByLookups(LineBreakTable table)
    {
        int found = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            LineBreakProperties properties = table.Get(i * 1_114);
            found += (int)properties.Class + (properties.IsEastAsian ? 1 : 0) + (properties.IsUnassignedPictographic ? 1 : 0);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(found > 0);
        return allocated;
    }

    private static byte[] ReadEntry(ZipArchive package, string name)
    {
        ZipArchiveEntry? entry = package.GetEntry(name);
        Assert.True(entry is not null, $"The package has no {name}.");
        using Stream stream = entry.Open();
        using MemoryStream content = new();
        stream.CopyTo(content);
        return content.ToArray();
    }

    private static async Task PackTextAsync(string root, string output)
    {
        string configuration = typeof(LineBreakTableTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        ProcessStartInfo start = new("dotnet")
        {
            ArgumentList =
            {
                "pack", Path.Combine(root, "src", "BrutalEngine.Text", "BrutalEngine.Text.csproj"), "-c", configuration, "--no-build",
                "--no-restore", "-o", output, "-p:NuspecOutputPath=" + Path.Combine(output, "nuspec") + Path.DirectorySeparatorChar,
                "-p:EnablePackageValidation=false", "-nologo",
            },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = root,
        };

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(TimeSpan.FromMinutes(4)))
        {
            // Wait for the killed tree to exit, so its files are closed before the caller deletes them.
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail("dotnet pack didn't finish in 4 minutes.");
        }

        string log = await stdout + await stderr;
        Assert.True(process.ExitCode == 0, $"dotnet pack exited with {process.ExitCode}:\n{log}");
    }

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
