using System;
using System.Linq;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Modules;

public sealed class ModuleEnumTests
{
    // Written by hand from docs/design/runtime.md section 3 (ModuleFailurePolicy and ModuleState). Never generated from
    // the enums, so a renumbered, renamed, added or removed member fails here.
    private static readonly (Type Enum, string Name, int Value)[] _noteTable =
    [
        (typeof(ModuleFailurePolicy), "Fatal", 0),
        (typeof(ModuleFailurePolicy), "Degradable", 1),

        (typeof(ModuleState), "Registered", 0),
        (typeof(ModuleState), "Started", 1),
        (typeof(ModuleState), "Degraded", 2),
        (typeof(ModuleState), "Stopped", 3),
    ];

    public static TheoryData<Type, string, int> NoteRows
    {
        get
        {
            TheoryData<Type, string, int> rows = [];
            foreach ((Type type, string name, int value) in _noteTable)
            {
                rows.Add(type, name, value);
            }

            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(NoteRows))]
    public void Member_HasTheNoteValue(Type type, string name, int value)
    {
        Assert.True(Enum.IsDefined(type, name), $"{type.Name}.{name} is missing.");
        Assert.Equal(value, Convert.ToInt32(Enum.Parse(type, name), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(typeof(ModuleFailurePolicy))]
    [InlineData(typeof(ModuleState))]
    public void Enum_HasOnlyTheNoteMembers(Type type)
    {
        string[] expected = [.. _noteTable.Where(row => row.Enum == type).Select(row => row.Name)];

        Assert.Equal(expected, Enum.GetNames(type));
    }
}
