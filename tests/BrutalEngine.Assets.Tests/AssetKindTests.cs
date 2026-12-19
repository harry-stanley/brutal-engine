using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using CsCheck;
using Xunit;

namespace BrutalEngine.Assets.Tests;

public sealed class AssetKindTests
{
    // Every character a code may hold, and the first and last of each range.
    private const string CodeCharacters = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const string RangeEdges = "09AZaz";

    // The character every test code holds where the character under test isn't: 'K', byte 0x4B.
    private const char Filler = 'K';

    // Iterations for the allocation window: enough that one stray allocation per call can't hide in rounding.
    private const int AllocationIterations = 1_000;

    private static string[] EntryPoints => ["FromCode", "TryFromCode", "FromValue"];

    public static TheoryData<string, char> RangeEdgeRows
    {
        get
        {
            TheoryData<string, char> rows = [];
            foreach (string entry in EntryPoints)
            {
                foreach (char c in RangeEdges)
                {
                    rows.Add(entry, c);
                }
            }

            return rows;
        }
    }

    public static TheoryData<string, int> JustOutsideRows
    {
        get
        {
            // The neighbour below and above each range, a non-ASCII letter, NUL, a letter whose low byte is 'A'
            // (U+0141) and a non-ASCII digit (U+0663). FromValue reads bytes, so its rows are the byte forms: the
            // neighbours, 0xE9 (the non-ASCII letter's Latin-1 byte), NUL and 0xC1 ('A' with the high bit set).
            int[] characters = ['/', ':', '@', '[', '`', '{', 0x00E9, 0x0000, 0x0141, 0x0663];
            int[] bytes = ['/', ':', '@', '[', '`', '{', 0xE9, 0x00, 0xC1];
            TheoryData<string, int> rows = [];
            foreach (int c in characters)
            {
                rows.Add("FromCode", c);
                rows.Add("TryFromCode", c);
            }

            foreach (int b in bytes)
            {
                rows.Add("FromValue", b);
            }

            return rows;
        }
    }

    [Fact]
    public void FromCode_Blob_Value()
    {
        // B L O B is the bytes 42 4C 4F 42; read little-endian that is 0x424F4C42.
        Assert.Equal(0x424F4C42u, AssetKind.FromCode("BLOB").Value);
    }

    [Fact]
    public void EngineKinds_HaveCodeValues()
    {
        // TXTR = 54 58 54 52, BLOB = 42 4C 4F 42, ACLP = 41 43 4C 50, ASTM = 41 53 54 4D (ASCII, in code order).
        Assert.Equal(0x52545854u, AssetKind.Texture.Value);
        Assert.Equal(0x424F4C42u, AssetKind.Bytes.Value);
        Assert.Equal(0x504C4341u, AssetKind.AudioClip.Value);
        Assert.Equal(0x4D545341u, AssetKind.AudioStream.Value);

        Assert.Equal("TXTR", AssetKind.Texture.ToString());
        Assert.Equal("BLOB", AssetKind.Bytes.ToString());
        Assert.Equal("ACLP", AssetKind.AudioClip.ToString());
        Assert.Equal("ASTM", AssetKind.AudioStream.ToString());

        Assert.Equal(AssetKind.FromCode("TXTR"), AssetKind.Texture);
        Assert.Equal(AssetKind.FromCode("ASTM"), AssetKind.AudioStream);
    }

    [Theory]
    [MemberData(nameof(RangeEdgeRows))]
    public void Character_RangeEdges_Accepted(string entry, char c)
    {
        for (int position = 0; position < 4; position++)
        {
            string code = CodeWith(c, position);
            AssetKind kind = Create(entry, code, position);

            Assert.Equal(ExpectedValue(code), kind.Value);
            Assert.Equal(code, kind.ToString());
            Assert.False(kind.IsDefault);
        }
    }

    [Theory]
    [MemberData(nameof(JustOutsideRows))]
    public void Character_JustOutside_Rejected(string entry, int c)
    {
        for (int position = 0; position < 4; position++)
        {
            if (entry == "FromCode")
            {
                string code = CodeWith((char)c, position);
                ArgumentException exception = Assert.Throws<ArgumentException>(() => AssetKind.FromCode(code));
                Assert.Equal("code", exception.ParamName);
                Assert.Contains($"character {position} ", exception.Message, StringComparison.Ordinal);
            }
            else if (entry == "TryFromCode")
            {
                // The bad character after valid ones too, so a kind built up before the check can't leak out.
                Assert.False(AssetKind.TryFromCode(CodeWith((char)c, position), out AssetKind kind));
                Assert.True(kind.IsDefault);
                Assert.Equal(0u, kind.Value);
            }
            else
            {
                uint value = ValueWith((byte)c, position);
                ArgumentException exception = Assert.Throws<ArgumentException>(() => AssetKind.FromValue(value));
                Assert.Equal("value", exception.ParamName);
                Assert.Contains($"byte {position} ", exception.Message, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(5)]
    public void Length_Wrong_Rejected(int length)
    {
        // Valid characters only, so the length is the only thing wrong.
        string code = "ABCDE"[..length];

        ArgumentException exception = Assert.Throws<ArgumentException>(() => AssetKind.FromCode(code));
        Assert.Equal("code", exception.ParamName);
        Assert.Contains($"has {length} characters", exception.Message, StringComparison.Ordinal);

        Assert.False(AssetKind.TryFromCode(code, out AssetKind kind));
        Assert.True(kind.IsDefault);
    }

    [Fact]
    public void FromCode_Null_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => AssetKind.FromCode(null!));

        Assert.Equal("code", exception.ParamName);
    }

    [Fact]
    public void FromValue_Zero_Throws()
    {
        // The value of default(AssetKind) isn't a code: four NUL bytes.
        ArgumentException exception = Assert.Throws<ArgumentException>(() => AssetKind.FromValue(0));

        Assert.Equal("value", exception.ParamName);
        Assert.Contains("byte 0 ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TryFromCode_Slice_ReadsOnlyTheSpan()
    {
        Assert.True(AssetKind.TryFromCode("xxBLOBxx".AsSpan(2, 4), out AssetKind kind));

        Assert.Equal(AssetKind.Bytes, kind);
    }

    [Fact]
    public void Code_Value_RoundTrip()
    {
        // Each character is a range edge a quarter of the time, otherwise any valid character.
        Gen<char> edge = Gen.Int[0, RangeEdges.Length - 1].Select(i => RangeEdges[i]);
        Gen<char> any = Gen.Int[0, CodeCharacters.Length - 1].Select(i => CodeCharacters[i]);
        Gen<string> codes = Gen.Frequency((1, edge), (3, any)).Array[4].Select(chars => new string(chars));

        codes.Sample(code =>
        {
            var kind = AssetKind.FromCode(code);

            Assert.Equal(ExpectedValue(code), kind.Value);
            Assert.Equal(code, kind.ToString());
            Assert.False(kind.IsDefault);
            Assert.Equal(kind, AssetKind.FromValue(kind.Value));
            Assert.Equal(kind, AssetKind.FromCode(kind.ToString()));
            Assert.True(AssetKind.TryFromCode(code, out AssetKind tried));
            Assert.Equal(kind, tried);
        });
    }

    [Fact]
    public void FromValue_AnyValue_AcceptsOnlyCodeBytes()
    {
        // Bytes near the ranges are over-sampled: every valid character, each neighbour outside a range, NUL, 0xC1
        // ('A' with the high bit set) and 0xFF; the rest are any byte.
        const string near = CodeCharacters + "/:@[`{\u0000\u00C1\u00FF";
        Gen<byte> nearByte = Gen.Int[0, near.Length - 1].Select(i => (byte)near[i]);
        Gen<uint> values = Gen.Frequency((3, nearByte), (1, Gen.Byte)).Array[4]
            .Select(b => BinaryPrimitives.ReadUInt32LittleEndian(b));

        values.Sample(value =>
        {
            bool valid = true;
            for (int i = 0; i < 4; i++)
            {
                valid &= CodeCharacters.Contains((char)((value >> (8 * i)) & 0xFF), StringComparison.Ordinal);
            }

            if (valid)
            {
                Assert.Equal(value, AssetKind.FromValue(value).Value);
            }
            else
            {
                Assert.Throws<ArgumentException>(() => AssetKind.FromValue(value));
            }
        });
    }

    [Fact]
    public void Default_IsDefault_WritesNone()
    {
        AssetKind kind = default;

        Assert.True(kind.IsDefault);
        Assert.Equal(0u, kind.Value);
        Assert.Equal("none", kind.ToString());

        // The lowest code, and the engine kinds, are not default.
        Assert.False(AssetKind.FromCode("0000").IsDefault);
        Assert.False(AssetKind.Texture.IsDefault);
        Assert.False(AssetKind.Bytes.IsDefault);
        Assert.False(AssetKind.AudioClip.IsDefault);
        Assert.False(AssetKind.AudioStream.IsDefault);
    }

    [Theory]
    [InlineData("ABCD", "ABCD", true)]
    [InlineData("ABCD", "BBCD", false)]
    [InlineData("ABCD", "ABCE", false)]
    [InlineData("abcd", "ABCD", false)]
    [InlineData("TXTR", "RTXT", false)]
    public void Equality_AgreesWithOperatorsAndHash(string leftCode, string rightCode, bool equal)
    {
        // The two sides come from different entry points, so equality is by value, not by route.
        var left = AssetKind.FromCode(leftCode);
        var right = AssetKind.FromValue(ExpectedValue(rightCode));

        Assert.Equal(equal, left.Equals(right));
        Assert.Equal(equal, right.Equals(left));
        Assert.Equal(equal, left.Equals((object)right));
        Assert.Equal(equal, left == right);
        Assert.Equal(!equal, left != right);
        if (equal)
        {
            Assert.Equal(left.GetHashCode(), right.GetHashCode());
        }
    }

    [Fact]
    public void Equality_Default_EqualsOnlyDefault()
    {
        AssetKind none = default;

        Assert.True(none.Equals(default));
        Assert.True(none == default);
        Assert.False(none != default);
        Assert.Equal(default(AssetKind).GetHashCode(), none.GetHashCode());
        Assert.False(none == AssetKind.Bytes);
        Assert.True(none != AssetKind.Bytes);
    }

    [Fact]
    public void Equals_OtherObject_False()
    {
        AssetKind kind = AssetKind.Bytes;

        Assert.False(kind.Equals(null));
        Assert.False(kind.Equals((object)kind.Value));
        Assert.False(kind.Equals((object)"BLOB"));
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        const string code = "BLOB";
        const string wrongLength = "BLO";
        const string wrongCharacter = "BLO[";
        object boxed = AssetKind.Bytes;

        // Warm up every measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(code, wrongLength, wrongCharacter, boxed);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            checksum += Exercise(code, wrongLength, wrongCharacter, boxed);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(string code, string wrongLength, string wrongCharacter, object boxed)
    {
        var fromCode = AssetKind.FromCode(code);
        bool tried = AssetKind.TryFromCode(code, out AssetKind triedKind);
        bool lengthFails = AssetKind.TryFromCode(wrongLength, out AssetKind lengthKind);
        bool characterFails = AssetKind.TryFromCode(wrongCharacter, out AssetKind characterKind);
        var fromValue = AssetKind.FromValue(fromCode.Value);

        long sum = (long)fromCode.Value + triedKind.Value + fromValue.Value;
        sum += tried ? 1 : 2;
        sum += lengthFails ? 1 : 2;
        sum += characterFails ? 1 : 2;
        sum += lengthKind.IsDefault ? 1 : 2;
        sum += characterKind.IsDefault ? 1 : 2;
        sum += (long)AssetKind.Texture.Value + AssetKind.Bytes.Value + AssetKind.AudioClip.Value + AssetKind.AudioStream.Value;
        sum += fromCode.Equals(triedKind) ? 1 : 2;
        sum += fromCode.Equals(boxed) ? 1 : 2;
        sum += fromCode.GetHashCode();
        sum += fromCode == fromValue ? 1 : 2;
        sum += fromCode != AssetKind.Texture ? 1 : 2;
        return sum;
    }

    // The test's own reading of the rule: the code's ASCII bytes, in order, as a little-endian 32-bit value.
    private static uint ExpectedValue(string code) => BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(code));

    // A code of filler characters with c at the position.
    private static string CodeWith(char c, int position)
    {
        char[] chars = [Filler, Filler, Filler, Filler];
        chars[position] = c;
        return new string(chars);
    }

    // The value of a code of filler characters with the byte at the position (byte 0 is the code's first character).
    private static uint ValueWith(byte b, int position)
    {
        byte[] bytes = [(byte)Filler, (byte)Filler, (byte)Filler, (byte)Filler];
        bytes[position] = b;
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    private static AssetKind Create(string entry, string code, int position)
    {
        switch (entry)
        {
            case "FromCode":
                return AssetKind.FromCode(code);
            case "TryFromCode":
                Assert.True(AssetKind.TryFromCode(code, out AssetKind kind));
                return kind;
            default:
                return AssetKind.FromValue(ValueWith((byte)code[position], position));
        }
    }
}
