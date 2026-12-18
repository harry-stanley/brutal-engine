using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class ActionIdTests
{
    private const ushort Slot = 0x0102;
    private const uint Token = 0xA0B0_C0D0;

    [Fact]
    public void Default_IsDefault_True()
    {
        Assert.True(default(ActionId).IsDefault);
    }

    [Theory]
    [InlineData(1u, ActionKind.Button)]
    [InlineData(0x8000_0000u, ActionKind.Axis1D)]
    [InlineData(uint.MaxValue, ActionKind.Axis2D)]
    public void NonZeroToken_SlotZero_IsNotDefault(uint token, ActionKind kind)
    {
        Assert.False(new ActionId(0, token, kind).IsDefault);
    }

    [Theory]
    [InlineData((ushort)1)]
    [InlineData((ushort)0x1234)]
    [InlineData(ushort.MaxValue)]
    public void NonZeroToken_AnySlot_IsNotDefault(ushort slot)
    {
        Assert.False(new ActionId(slot, 1, ActionKind.Button).IsDefault);
    }

    [Theory]
    [InlineData((ushort)0, ActionKind.Button)]
    [InlineData((ushort)1, ActionKind.Axis1D)]
    [InlineData(ushort.MaxValue, ActionKind.Axis2D)]
    public void ZeroToken_AnySlotAndKind_IsDefault(ushort slot, ActionKind kind)
    {
        Assert.True(new ActionId(slot, 0, kind).IsDefault);
    }

    [Fact]
    public void Default_KindIsButton_SlotAndTokenZero()
    {
        ActionId id = default;

        Assert.Equal(ActionKind.Button, id.Kind);
        Assert.Equal(0, id.Slot);
        Assert.Equal(0u, id.Token);
    }

    [Theory]
    [InlineData((ushort)0x0102, 0xA0B0_C0D0u, ActionKind.Axis1D)]
    [InlineData(ushort.MaxValue, uint.MaxValue, ActionKind.Axis2D)]
    [InlineData((ushort)7, 3u, ActionKind.Button)]
    public void Constructor_KeepsEachField(ushort slot, uint token, ActionKind kind)
    {
        ActionId id = new(slot, token, kind);

        Assert.Equal(slot, id.Slot);
        Assert.Equal(token, id.Token);
        Assert.Equal(kind, id.Kind);
    }

    [Theory]
    [InlineData("slot")]
    [InlineData("token")]
    [InlineData("kind")]
    public void Equality_DiffersOnEachField(string field)
    {
        ActionId id = new(Slot, Token, ActionKind.Axis1D);
        ActionId other = field switch
        {
            "slot" => new(Slot + 1, Token, ActionKind.Axis1D),
            "token" => new(Slot, Token + 1, ActionKind.Axis1D),
            "kind" => new(Slot, Token, ActionKind.Axis2D),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        Assert.False(id.Equals(other));
        Assert.False(id == other);
        Assert.True(id != other);
    }

    [Fact]
    public void Equality_SameFields_EqualWithSameHashCode()
    {
        ActionId id = new(Slot, Token, ActionKind.Axis2D);
        ActionId same = new(Slot, Token, ActionKind.Axis2D);

        Assert.True(id.Equals(same));
        Assert.True(id == same);
        Assert.False(id != same);
        Assert.Equal(id.GetHashCode(), same.GetHashCode());
    }

    [Fact]
    public void Equality_ExactlyWhenEveryFieldIsEqual()
    {
        // Small domains, so equal pairs and pairs differing in one field both come up often.
        Gen<ActionId> genId = Gen.Select(Gen.UShort[0, 2], Gen.UInt[0, 2], Gen.Byte[0, 2])
            .Select((slot, token, kind) => new ActionId(slot, token, (ActionKind)kind));

        Gen.Select(genId, genId).Sample((a, b) =>
        {
            bool fieldsEqual = a.Slot == b.Slot && a.Token == b.Token && a.Kind == b.Kind;
            Assert.Equal(fieldsEqual, a.Equals(b));
            Assert.Equal(fieldsEqual, a == b);
            if (fieldsEqual)
            {
                Assert.Equal(a.GetHashCode(), b.GetHashCode());
            }
        });
    }

    [Fact]
    public void Layout_SizeAndFields()
    {
        FieldInfo[] fields = typeof(ActionId).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        string[] actual = [.. fields.Select(f => f.FieldType.Name + " " + f.Name).Order(StringComparer.Ordinal)];

        Assert.Equal(["ActionKind _kind", "UInt16 _slot", "UInt32 _token"], actual);
        Assert.Equal(8, Unsafe.SizeOf<ActionId>());
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxed = new ActionId(Slot, Token, ActionKind.Axis1D);
        _ = Exercise(boxed, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(boxed, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Calls every ActionId and typed id member except ToString, folding each result into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(object boxed, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            ActionId id = new((ushort)i, (uint)i + 1, (ActionKind)(i % 3));
            ActionId other = new((ushort)i, (uint)i + 1, ActionKind.Axis1D);
            checksum += (long)id.Kind + id.Slot + id.Token + (id.IsDefault ? 1 : 0);
            checksum += id.GetHashCode();
            checksum += id.Equals(other) ? 1 : 0;
            checksum += id == other ? 1 : 0;
            checksum += id != other ? 1 : 0;
            checksum += id.Equals(boxed) ? 1 : 0;

            checksum += TypedMembers(new ActionId((ushort)i, (uint)i + 1, ActionKind.Button), other, boxed);
        }

        return checksum;
    }

    // Calls every member of the three typed ids except ToString. button is a Button id, axis an Axis1D id.
    private static long TypedMembers(ActionId button, ActionId axis, object boxed)
    {
        ActionId axis2D = new(axis.Slot, axis.Token, ActionKind.Axis2D);
        ButtonAction b = new(button);
        ButtonAction b2 = new(button);
        Axis1DAction a1 = new(axis);
        Axis1DAction a12 = new(axis);
        Axis2DAction a2 = new(axis2D);
        Axis2DAction a22 = new(axis2D);

        long checksum = b.Id.Token + a1.Id.Token + a2.Id.Token;
        checksum += b.GetHashCode() + a1.GetHashCode() + a2.GetHashCode();
        checksum += (b.Equals(b2) ? 1 : 0) + (b == b2 ? 1 : 0) + (b != b2 ? 1 : 0) + (b.Equals(boxed) ? 1 : 0);
        checksum += (a1.Equals(a12) ? 1 : 0) + (a1 == a12 ? 1 : 0) + (a1 != a12 ? 1 : 0) + (a1.Equals(boxed) ? 1 : 0);
        checksum += (a2.Equals(a22) ? 1 : 0) + (a2 == a22 ? 1 : 0) + (a2 != a22 ? 1 : 0) + (a2.Equals(boxed) ? 1 : 0);
        return checksum;
    }
}
