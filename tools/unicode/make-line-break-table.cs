// Makes the line-break table of BrutalEngine.Text from four files of the Unicode Character Database. The table's layout
// and rules are in docs/design/text.md, section 6, "The UAX #14 subset". From the repository's root:
//
//   dotnet run tools/unicode/make-line-break-table.cs -- src/BrutalEngine.Text/Unicode/LineBreak.bin [--check] [--from <folder>]
//
// It downloads the four files, or reads them from <folder> (by name, without the folders of the download address), and
// refuses one whose SHA-256 isn't the one written below. --check writes nothing: it compares <output> with the table.
// Exit codes: 0 when the table was written or <output> is up to date, 1 for a failure or a difference, 2 for wrong
// arguments. The same input gives the same bytes on every system.

// Directory.Build.props applies here too. No package is used, so there's nothing to lock and no NativeAOT compiler to get.
#:property RestorePackagesWithLockFile=false
#:property PublishAot=false
#:property ImplicitUsings=disable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

const string Address = "https://www.unicode.org/Public/18.0.0/ucd/";
const int CodePoints = 0x110000;
const int BlockSize = 128;
const int HeaderSize = 16;
const byte EastAsian = 0x40;
const byte UnassignedPictographic = 0x80;

byte[] unicodeVersion = [18, 0, 0];

// A class is stored as its place in this list, so the order is part of the format. QU_Pi and QU_Pf are QU characters
// whose General_Category is Pi or Pf.
string[] classes =
[
    "AL", "B2", "BA", "BB", "BK", "CB", "CL", "CM", "CP", "CR", "EB", "EM", "EX", "GL", "H2", "H3", "HH", "HL", "HY", "ID", "IN",
    "IS", "JL", "JT", "JV", "LF", "NL", "NS", "NU", "OP", "PO", "PR", "QU", "QU_Pi", "QU_Pf", "RI", "SP", "SY", "WJ", "ZW", "ZWJ",
];

string? output = null;
string? folder = null;
bool check = false;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--check")
    {
        check = true;
    }
    else if (args[i] == "--from" && i + 1 < args.Length)
    {
        folder = args[++i];
    }
    else if (output is null && !args[i].StartsWith('-'))
    {
        output = args[i];
    }
    else
    {
        output = null;
        break;
    }
}

if (string.IsNullOrEmpty(output))
{
    Console.Error.WriteLine("Usage: dotnet run tools/unicode/make-line-break-table.cs -- <output> [--check] [--from <folder>]");
    return 2;
}

try
{
    byte[] table = MakeTable(
        lineBreaks: ReadProperty(await ReadFileAsync("LineBreak.txt", "ae8cf1970c73f3f1a12d77852df96c4b2b1723ca8b388e36bb5739250c6849de")),
        widths: ReadProperty(await ReadFileAsync("EastAsianWidth.txt", "a0cf29eacd00cfcaec4381c6b7c281685f18dbb4e7ff82b4076ccb342ca839aa")),
        categories: ReadProperty(
            await ReadFileAsync("extracted/DerivedGeneralCategory.txt", "d6b151d2d40ee9b1876d26f417980f45ffae47b6055ccf7203cb31f07a030f94")),
        pictographs: ReadProperty(
            await ReadFileAsync("emoji/emoji-data.txt", "80d00f8e616a0ef27fd6b8de3b758c06383b5d917e2977709578e68baf733bf1"),
            only: "Extended_Pictographic"));
    Console.WriteLine($"The table has {table.Length} bytes, SHA-256 {Hash(table)}.");

    if (!check)
    {
        await File.WriteAllBytesAsync(output, table);
        Console.WriteLine($"Wrote {output}.");
        return 0;
    }

    byte[] current = await File.ReadAllBytesAsync(output);
    bool isUpToDate = table.AsSpan().SequenceEqual(current);
    Console.WriteLine(isUpToDate ? $"{output} is up to date." : $"{output} differs from the table.");
    return isUpToDate ? 0 : 1;
}
catch (Exception exception) when (exception
    is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

async Task<string> ReadFileAsync(string path, string sha256)
{
    using HttpClient client = new();
    byte[] bytes = folder is null
        ? await client.GetByteArrayAsync(new Uri(Address + path))
        : await File.ReadAllBytesAsync(Path.Combine(folder, Path.GetFileName(path)));
    string actual = Hash(bytes);
    return actual == sha256
        ? Encoding.UTF8.GetString(bytes)
        : throw new InvalidDataException($"{path} is refused: its SHA-256 is {actual}, expected {sha256}.");
}

// A property's value for each code point: that of the file's @missing lines, then that of the data lines. With only, the
// file holds several properties, and that one is read.
static string?[] ReadProperty(string text, string? only = null)
{
    const string Missing = "# @missing:";
    string?[] values = new string?[CodePoints];
    string[] lines = text.Split('\n');
    IEnumerable<string> missing = lines.Where(line => line.StartsWith(Missing, StringComparison.Ordinal)).Select(line => line[Missing.Length..]);
    foreach (string line in missing.Concat(lines.Select(line => line.Split('#')[0])).Where(line => !string.IsNullOrWhiteSpace(line)))
    {
        string[] fields = line.Split(';', StringSplitOptions.TrimEntries);
        int[] range = [.. fields[0].Split("..").Select(point => int.Parse(point, NumberStyles.HexNumber, CultureInfo.InvariantCulture))];
        if (only is null || fields[1] == only)
        {
            Array.Fill(values, fields[1], range[0], range[^1] - range[0] + 1);
        }
    }

    return values;
}

// LB1's default resolution. The five Brahmic classes (AK, AP, AS, VF, VI), whose rule LB28a the engine leaves out, become
// what those characters were before the classes existed.
static string? Resolve(string? lineBreak, string? category) => lineBreak switch
{
    "AI" or "SG" or "XX" or "AK" or "AP" or "AS" => "AL",
    "SA" or "VF" or "VI" => category is "Mn" or "Mc" ? "CM" : "AL",
    "CJ" => "NS",
    "QU" when category is "Pi" or "Pf" => "QU_" + category,
    _ => lineBreak,
};

byte[] MakeTable(string?[] lineBreaks, string?[] widths, string?[] categories, string?[] pictographs)
{
    byte[] values = new byte[CodePoints];
    for (int point = 0; point < CodePoints; point++)
    {
        int place = Array.IndexOf(classes, Resolve(lineBreaks[point], categories[point]));
        if (place < 0 || categories[point] is null)
        {
            throw new InvalidDataException($"U+{point:X4} has the unknown class {lineBreaks[point]} or no category.");
        }

        values[point] = (byte)(place
            | (widths[point] is "F" or "W" or "H" ? EastAsian : 0)
            | (pictographs[point] is not null && categories[point] == "Cn" ? UnassignedPictographic : 0));
    }

    // Equal blocks are stored once, numbered in the order in which they first appear.
    List<byte[]> blocks = [];
    List<byte> numbers = [];
    foreach (byte[] block in values.Chunk(BlockSize))
    {
        int number = blocks.FindIndex(other => other.AsSpan().SequenceEqual(block));
        if (number < 0)
        {
            number = blocks.Count;
            blocks.Add(block);
        }

        numbers.Add(checked((byte)number));
    }

    byte[] content = [.. numbers, .. blocks.SelectMany(block => block)];
    byte[] header = new byte[HeaderSize];
    "BELB"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 1);
    unicodeVersion.CopyTo(header, 6);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)blocks.Count);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), Crc32(content));
    return [.. header, .. content];
}

// The CRC-32 of zlib and PNG.
static uint Crc32(byte[] data)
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

static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
