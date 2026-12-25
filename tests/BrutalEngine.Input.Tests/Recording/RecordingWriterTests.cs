using System;
using System.Buffers.Binary;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using BrutalEngine.Input.Recording;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// The bytes that RecordingWriter writes: the format of docs/design/input.md, section 7. RecordingWriterTests.Layout.cs has
// whole recordings, written out by hand.
public sealed partial class RecordingWriterTests
{
    // A start block without contexts and held keys, whose bindings are those of a map named m. Its 77 bytes are padded to
    // 80, so the first frame is at 144.
    private const int FirstFrame = 144;
    private const int Hash = 32;

    private static readonly byte[] _mapHash = [.. Enumerable.Range(0xA0, 32).Select(value => (byte)value)];

    [Fact]
    public void Recordings_AreIndependent()
    {
        byte[] mapHash = [.. _mapHash];
        RecordingWriter writer = new(1024, new() { MapHash = mapHash, Bindings = Bindings("m") });
        mapHash.AsSpan().Clear();

        InputRecording first = writer.ToRecording();
        byte[] bytes = first.ToBytes();
        first.ToBytes().AsSpan().Clear();

        Assert.Equal(bytes, first.ToBytes());
        Assert.Equal(bytes, writer.ToRecording().ToBytes());
        Assert.Equal(bytes, Writer(2048).ToRecording().ToBytes());
    }

    [Fact]
    public void Hash_CoversEverything()
    {
        InputMap map = InputMap.Create(new() { Name = "m", Contexts = [new() { Name = "c" }] }).Value;
        RecordingWriter writer = new(1024, new() { MapHash = map.ContentHash, Bindings = Bindings("m") });

        InputRecording recording = writer.ToRecording();

        byte[] bytes = recording.ToBytes();
        Assert.Equal(FirstFrame + Hash, bytes.Length);
        Assert.Equal(SHA256.HashData(bytes.AsSpan(..^Hash)), bytes[^Hash..]);
        Assert.Equal(map.ContentHash, recording.MapHash);
        Assert.Equal(0, recording.FrameCount);
    }

    [Fact]
    public void Properties_DoNotAllocate()
    {
        InputRecording recording = Writer().ToRecording();
        Assert.Equal(32, Read(recording, 1));
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long read = Read(recording, 1000);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(32_000, read);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Read(InputRecording recording, int rounds)
        {
            long sum = 0;
            for (int i = 0; i < rounds; i++)
            {
                sum += recording.FrameCount + recording.MapHash.Length;
            }

            return sum;
        }
    }

    [Theory]
    [InlineData(FirstFrame + Hash, true)]
    [InlineData(FirstFrame + Hash - 1, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(int.MinValue, false)]
    public void Start_MustFit(int capacity, bool fits)
    {
        if (fits)
        {
            Assert.Equal(capacity, Writer(capacity).ToRecording().ToBytes().Length);
            return;
        }

        ArgumentException exception = Assert.Throws<ArgumentException>(() => Writer(capacity));

        Assert.Equal("capacityBytes", exception.ParamName);
        Assert.Contains(
            FormattableString.Invariant($"The capacity is {capacity} bytes, and the recording takes 176 without a frame"),
            exception.Message,
            StringComparison.Ordinal);
    }

    private static RecordingWriter Writer(int capacity = 4096) => new(capacity, new() { MapHash = _mapHash, Bindings = Bindings("m") });

    private static UserBindings Bindings(string map, params UserBindingsEntry[] entries) => new(map, entries);

    private static ushort U16(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
