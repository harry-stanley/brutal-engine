using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioHandleTests
{
    private const int Iterations = 1_000;

    /// <summary>The three handle types, by name; each row runs once per type.</summary>
    public static TheoryData<string> Kinds => new("AudioVoice", "AudioBus", "AudioScope");

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Default_IsNone_NonNull_IsNot(string kind)
    {
        Assert.True(Probe(kind, default).IsNone);
        Assert.True(Probe(kind, Handle.Null).IsNone);
        Assert.Equal(Handle.Null, Probe(kind, default).Value);

        // Index 0 with generation 1 is the first handle an allocator issues: not none, although its index is 0.
        Handle[] nonNull = [new(0, 1), new(7, 1), new(0, 3), new(uint.MaxValue, uint.MaxValue), new(12, 0x8000_0000)];
        foreach (Handle handle in nonNull)
        {
            (bool isNone, Handle value) = Probe(kind, handle);
            Assert.False(isNone, $"{kind}({handle}) must not be none.");
            Assert.Equal(handle, value);
        }
    }

    [Fact]
    public void Default_EqualsANoneHandle_AndDefaultOfEachType()
    {
        Assert.Equal(default, new AudioVoice(Handle.Null));
        Assert.Equal(default, new AudioBus(Handle.Null));
        Assert.Equal(default, new AudioScope(Handle.Null));
        Assert.True(default(AudioVoice).IsNone);
        Assert.True(default(AudioBus).IsNone);
        Assert.True(default(AudioScope).IsNone);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Equality_IsHandles(string kind)
    {
        Handle handle = new(5, 9);
        Assert.True(Equal(kind, handle, new Handle(5, 9)));

        // Rows that differ in the index only, the generation only, and from the null handle.
        Assert.False(Equal(kind, handle, new Handle(6, 9)));
        Assert.False(Equal(kind, handle, new Handle(5, 10)));
        Assert.False(Equal(kind, handle, Handle.Null));
        Assert.False(Equal(kind, Handle.Null, handle));
        Assert.True(Equal(kind, Handle.Null, Handle.Null));
    }

    [Fact]
    public void Equality_DifferentHandleTypes_AreNotEqual()
    {
        Handle handle = new(3, 4);
        object voice = new AudioVoice(handle);
        object bus = new AudioBus(handle);
        object scope = new AudioScope(handle);

        Assert.False(voice.Equals(bus));
        Assert.False(bus.Equals(scope));
        Assert.False(scope.Equals(voice));
        Assert.True(voice.Equals(new AudioVoice(handle)));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Layout_EightBytesOneField(string kind)
    {
        (Type type, int size) = kind switch
        {
            "AudioVoice" => (typeof(AudioVoice), Unsafe.SizeOf<AudioVoice>()),
            "AudioBus" => (typeof(AudioBus), Unsafe.SizeOf<AudioBus>()),
            "AudioScope" => (typeof(AudioScope), Unsafe.SizeOf<AudioScope>()),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown handle type."),
        };

        Assert.Equal(8, size);
        FieldInfo field = Assert.Single(type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        Assert.Equal(typeof(Handle), field.FieldType);
        Assert.True(type.IsValueType);
        Assert.True(type.IsSealed);
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Warm up the exact calls first, so first-use runtime work (EqualityComparer<Handle>.Default) isn't counted.
        long checksum = Exercise(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    /// <summary>
    /// Calls every member of the three handles except <c>ToString</c> and <c>Equals(object)</c>, folding each result
    /// into a checksum so none is dropped.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int iterations)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            Handle handle = new((uint)i, (uint)i + 1);
            Handle next = new((uint)i + 1, (uint)i + 1);

            AudioVoice voice = new(handle);
            AudioVoice otherVoice = voice with { Value = next };
            voice.Deconstruct(out Handle voiceValue);
            checksum += (long)voice.Value.RawValue + (long)voiceValue.RawValue + (voice.IsNone ? 1 : 2);
            checksum += voice.Equals(otherVoice) ? 1 : 2;
            checksum += voice == otherVoice || voice != otherVoice ? voice.GetHashCode() : 0;

            AudioBus bus = new(handle);
            AudioBus otherBus = bus with { Value = next };
            bus.Deconstruct(out Handle busValue);
            checksum += (long)bus.Value.RawValue + (long)busValue.RawValue + (bus.IsNone ? 1 : 2);
            checksum += bus.Equals(otherBus) ? 1 : 2;
            checksum += bus == otherBus || bus != otherBus ? bus.GetHashCode() : 0;

            AudioScope scope = new(handle);
            AudioScope otherScope = scope with { Value = next };
            scope.Deconstruct(out Handle scopeValue);
            checksum += (long)scope.Value.RawValue + (long)scopeValue.RawValue + (scope.IsNone ? 1 : 2);
            checksum += scope.Equals(otherScope) ? 1 : 2;
            checksum += scope == otherScope || scope != otherScope ? scope.GetHashCode() : 0;
        }

        return checksum;
    }

    private static (bool IsNone, Handle Value) Probe(string kind, Handle handle) => kind switch
    {
        "AudioVoice" => (new AudioVoice(handle).IsNone, new AudioVoice(handle).Value),
        "AudioBus" => (new AudioBus(handle).IsNone, new AudioBus(handle).Value),
        "AudioScope" => (new AudioScope(handle).IsNone, new AudioScope(handle).Value),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown handle type."),
    };

    /// <summary>
    /// Compares two handles of one kind through every equality member, asserts they all agree (and that equal values
    /// hash alike), and returns the result.
    /// </summary>
    private static bool Equal(string kind, Handle a, Handle b)
    {
        (bool equals, bool op, bool notOp, bool sameHash) = kind switch
        {
            "AudioVoice" => Compare(new AudioVoice(a), new AudioVoice(b)),
            "AudioBus" => Compare(new AudioBus(a), new AudioBus(b)),
            "AudioScope" => Compare(new AudioScope(a), new AudioScope(b)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown handle type."),
        };

        Assert.Equal(equals, op);
        Assert.Equal(equals, !notOp);
        Assert.Equal(a == b, equals);
        if (equals)
        {
            Assert.True(sameHash);
        }

        return equals;
    }

    private static (bool AreEqual, bool Op, bool NotOp, bool SameHash) Compare(AudioVoice x, AudioVoice y) =>
        (x.Equals(y), x == y, x != y, x.GetHashCode() == y.GetHashCode());

    private static (bool AreEqual, bool Op, bool NotOp, bool SameHash) Compare(AudioBus x, AudioBus y) =>
        (x.Equals(y), x == y, x != y, x.GetHashCode() == y.GetHashCode());

    private static (bool AreEqual, bool Op, bool NotOp, bool SameHash) Compare(AudioScope x, AudioScope y) =>
        (x.Equals(y), x == y, x != y, x.GetHashCode() == y.GetHashCode());
}
