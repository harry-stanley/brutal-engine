using System;
using Xunit;

namespace BrutalEngine.Input.Tests;

/// <summary>
/// <see cref="ButtonAction"/>, <see cref="Axis1DAction"/> and <see cref="Axis2DAction"/>. Each row names the typed id
/// by the kind it requires and makes it through <see cref="CreateAndReadId"/>, so every type gets every row.
/// </summary>
public sealed class TypedActionTests
{
    private const ushort Slot = 0x0102;
    private const uint Token = 0xA0B0_C0D0;

    public static TheoryData<ActionKind, ActionKind> OtherKinds()
    {
        TheoryData<ActionKind, ActionKind> rows = [];
        foreach (ActionKind type in Enum.GetValues<ActionKind>())
        {
            foreach (ActionKind kind in Enum.GetValues<ActionKind>())
            {
                if (kind != type)
                {
                    rows.Add(type, kind);
                }
            }
        }

        return rows;
    }

    [Theory]
    [InlineData(ActionKind.Button)]
    [InlineData(ActionKind.Axis1D)]
    [InlineData(ActionKind.Axis2D)]
    public void Create_MatchingKind_ExposesId(ActionKind type)
    {
        ActionId id = new(Slot, Token, type);

        Assert.Equal(id, CreateAndReadId(type, id));
    }

    [Theory]
    [InlineData(ActionKind.Button)]
    [InlineData(ActionKind.Axis1D)]
    [InlineData(ActionKind.Axis2D)]
    public void Create_SlotZeroTokenOne_ExposesId(ActionKind type)
    {
        // The smallest id a service can issue: slot 0 is a real slot, only token 0 is default.
        ActionId id = new(0, 1, type);

        Assert.Equal(id, CreateAndReadId(type, id));
    }

    [Theory]
    [MemberData(nameof(OtherKinds))]
    public void Create_OtherKind_Throws(ActionKind type, ActionKind kind)
    {
        ActionId id = new(Slot, Token, kind);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => CreateAndReadId(type, id));

        Assert.Equal("id", ex.ParamName);
        Assert.Contains($"The action id is for a {kind} action; a {type} action is required.", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ActionKind.Button)]
    [InlineData(ActionKind.Axis1D)]
    [InlineData(ActionKind.Axis2D)]
    public void Create_DefaultId_Throws(ActionKind type)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => CreateAndReadId(type, default));

        Assert.Equal("id", ex.ParamName);
        Assert.Contains(
            $"The action id is default(ActionId), which identifies no action; a {type} action is required.",
            ex.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ActionKind.Button)]
    [InlineData(ActionKind.Axis1D)]
    [InlineData(ActionKind.Axis2D)]
    public void Create_ZeroTokenWithMatchingKindAndSlot_Throws(ActionKind type)
    {
        // A default id is told by its token alone: a zero token is refused whatever the slot and kind.
        ActionId id = new(Slot, 0, type);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => CreateAndReadId(type, id));

        Assert.Equal("id", ex.ParamName);
        Assert.Contains("default(ActionId)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_IdIsDefault()
    {
        Assert.True(default(ButtonAction).Id.IsDefault);
        Assert.True(default(Axis1DAction).Id.IsDefault);
        Assert.True(default(Axis2DAction).Id.IsDefault);
    }

    [Fact]
    public void ButtonAction_Equality_ComparesId()
    {
        ButtonAction a = new(new ActionId(Slot, Token, ActionKind.Button));
        ButtonAction same = new(new ActionId(Slot, Token, ActionKind.Button));
        ButtonAction other = new(new ActionId(Slot + 1, Token, ActionKind.Button));

        Assert.True(a == same);
        Assert.Equal(a.GetHashCode(), same.GetHashCode());
        Assert.True(a != other);
    }

    [Fact]
    public void Axis1DAction_Equality_ComparesId()
    {
        Axis1DAction a = new(new ActionId(Slot, Token, ActionKind.Axis1D));
        Axis1DAction same = new(new ActionId(Slot, Token, ActionKind.Axis1D));
        Axis1DAction other = new(new ActionId(Slot, Token + 1, ActionKind.Axis1D));

        Assert.True(a == same);
        Assert.Equal(a.GetHashCode(), same.GetHashCode());
        Assert.True(a != other);
    }

    [Fact]
    public void Axis2DAction_Equality_ComparesId()
    {
        Axis2DAction a = new(new ActionId(Slot, Token, ActionKind.Axis2D));
        Axis2DAction same = new(new ActionId(Slot, Token, ActionKind.Axis2D));
        Axis2DAction other = new(new ActionId(Slot + 1, Token, ActionKind.Axis2D));

        Assert.True(a == same);
        Assert.Equal(a.GetHashCode(), same.GetHashCode());
        Assert.True(a != other);
    }

    private static ActionId CreateAndReadId(ActionKind type, ActionId id) => type switch
    {
        ActionKind.Button => new ButtonAction(id).Id,
        ActionKind.Axis1D => new Axis1DAction(id).Id,
        ActionKind.Axis2D => new Axis2DAction(id).Id,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}
