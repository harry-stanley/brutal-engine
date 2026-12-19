using System;
using System.Linq;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Results;

public sealed class HostEnumTests
{
    // Written by hand from docs/design/runtime.md: HostExitCode in section 1, HostStep and HostPhase in section 2.
    // Never generated from the enums, so a renumbered, renamed, added or removed member fails here.
    private static readonly (Type Enum, string Name, int Value)[] _noteTable =
    [
        (typeof(HostExitCode), "Success", 0),
        (typeof(HostExitCode), "ValidationMessages", 2),
        (typeof(HostExitCode), "StartupFailed", 3),
        (typeof(HostExitCode), "RuntimeFailure", 4),
        (typeof(HostExitCode), "Usage", 64),
        (typeof(HostExitCode), "Crashed", 70),

        (typeof(HostStep), "None", 0),
        // Section 16, PJ-1: failures before the host starts.
        (typeof(HostStep), "Project", 5),
        (typeof(HostStep), "Configure", 10),
        (typeof(HostStep), "Logging", 20),
        (typeof(HostStep), "GraphicsBackend", 30),
        (typeof(HostStep), "Platform", 40),
        (typeof(HostStep), "UserData", 50),
        (typeof(HostStep), "Window", 60),
        (typeof(HostStep), "GraphicsDevice", 70),
        // 80 and 90 are reserved for the audio device and the asset database: no member has them.
        (typeof(HostStep), "World", 95),
        (typeof(HostStep), "Modules", 100),
        (typeof(HostStep), "Splash", 110),
        (typeof(HostStep), "GameInitialize", 120),
        (typeof(HostStep), "Running", 130),
        (typeof(HostStep), "GameShutdown", 140),
        (typeof(HostStep), "ModulesStop", 150),
        (typeof(HostStep), "Teardown", 160),
        (typeof(HostStep), "LeakCheck", 170),

        (typeof(HostPhase), "Starting", 0),
        (typeof(HostPhase), "Splash", 1),
        (typeof(HostPhase), "Running", 2),
        (typeof(HostPhase), "ShuttingDown", 3),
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

    public static TheoryData<Type> Enums => [typeof(HostExitCode), typeof(HostStep), typeof(HostPhase)];

    [Theory]
    [MemberData(nameof(NoteRows))]
    public void Values_MatchNote(Type enumType, string name, int value)
    {
        Assert.Contains(name, Enum.GetNames(enumType));
        Assert.Equal(value, Convert.ToInt32(Enum.Parse(enumType, name, ignoreCase: false), provider: null));
    }

    [Theory]
    [MemberData(nameof(Enums))]
    public void NoExtraMembers(Type enumType)
    {
        // Compares every member, name and value, against the note's rows for this enum: a duplicated or extra member
        // fails even when the count happens to match.
        string[] expected =
        [
            .. _noteTable.Where(row => row.Enum == enumType).Select(row => Row(row.Name, row.Value)).Order(StringComparer.Ordinal),
        ];
        string[] actual =
        [
            .. Enum.GetValues(enumType)
                .Cast<object>()
                .Select(value => Row(Enum.GetName(enumType, value)!, Convert.ToInt32(value, provider: null)))
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(expected, actual);
        Assert.Equal(expected.Length, Enum.GetNames(enumType).Length);
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(enumType));
        Assert.False(enumType.IsDefined(typeof(FlagsAttribute), inherit: false));
    }

    [Theory]
    [InlineData(80)]
    [InlineData(90)]
    public void HostStep_ReservedValues_AreNotMembers(int value) => Assert.False(Enum.IsDefined((HostStep)value));

    private static string Row(string name, int value) => FormattableString.Invariant($"{name}={value}");
}
