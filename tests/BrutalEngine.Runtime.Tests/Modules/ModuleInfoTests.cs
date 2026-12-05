using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Modules;

public sealed class ModuleInfoTests
{
    private const string NameRule = "must be 1 to 64 characters, each an ASCII letter or digit, '.', '_' or '-'";

    // [A-Za-z0-9._-]{1,64} (docs/design/runtime.md section 3): both ends of the length and of each character range, every
    // allowed punctuation character, the characters just outside each range and next to each punctuation character, a
    // non-ASCII letter and digit, whitespace, and a bad character after or before good ones.
    private static readonly (string? Name, bool Valid)[] _names =
    [
        (null, false), ("", false), (new string('a', 64), true), (new string('a', 65), false),
        ("A", true), ("Z", true), ("a", true), ("z", true), ("0", true), ("9", true),
        (".", true), ("_", true), ("-", true), ("Engine.Audio_2-x", true),
        ("/", false), (":", false), ("@", false), ("[", false), ("`", false), ("{", false),
        (",", false), ("^", false), ("é", false), ("٣", false), (" ", false), ("\t", false),
        ("a b", false), ("ab/", false), ("/ab", false),
    ];

    public static TheoryData<string, string?, bool> NameRows
    {
        get
        {
            TheoryData<string, string?, bool> rows = [];
            foreach ((string? name, bool valid) in _names)
            {
                rows.Add(nameof(ModuleInfo.Name), name, valid);
                rows.Add(nameof(ModuleInfo.DependsOn), name, valid);
            }

            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(NameRows))]
    public void Validation(string property, string? name, bool valid)
    {
        bool isName = property == nameof(ModuleInfo.Name);
        string[] dependsOn = ["first", name!];
        ModuleInfo Create() => isName ? new ModuleInfo { Name = name! } : new ModuleInfo { Name = "m", DependsOn = dependsOn };

        if (valid)
        {
            ModuleInfo info = Create();
            Assert.Equal(isName ? name : "m", info.Name);
            Assert.Same(isName ? info.DependsOn : dependsOn, info.DependsOn);
            return;
        }

        ArgumentException exception = Assert.Throws<ArgumentException>(Create);
        Assert.Contains((isName ? "ModuleInfo.Name " : "ModuleInfo.DependsOn[1] ") + NameRule, exception.Message, StringComparison.Ordinal);
        Assert.Contains(name is null ? "got null" : $"got '{name}'", exception.Message, StringComparison.Ordinal);
        Assert.Equal("value", exception.ParamName);
    }

    [Fact]
    public void Defaults()
    {
        var info = new ModuleInfo { Name = "audio" };

        Assert.Equal("audio", info.Name);
        Assert.Empty(info.DependsOn);
        Assert.Equal(ModuleFailurePolicy.Fatal, info.OnStartFailure);
    }

    [Fact]
    public void DependsOn_List_KeptAsGiven()
    {
        List<string> dependsOn = ["core", "core", "render"];

        var info = new ModuleInfo { Name = "audio", DependsOn = dependsOn };

        Assert.Same(dependsOn, info.DependsOn);
        Assert.Equal(["core", "core", "render"], info.DependsOn);
    }

    [Fact]
    public void DependsOn_Null_ThrowsArgumentNullException()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => new ModuleInfo { Name = "m", DependsOn = null! });

        Assert.Equal("value", exception.ParamName);
    }

    [Fact]
    public void DependsOn_InvalidFirstEntry_NamesIndexZero()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => new ModuleInfo { Name = "m", DependsOn = ["bad name", "ok"] });

        Assert.Contains("ModuleInfo.DependsOn[0] " + NameRule, exception.Message, StringComparison.Ordinal);
    }

    public static TheoryData<int> UndefinedPolicies => [-1, int.MinValue, 2, int.MaxValue];

    [Theory]
    [MemberData(nameof(UndefinedPolicies))]
    public void OnStartFailure_Undefined_ThrowsArgumentOutOfRangeException(int value)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => new ModuleInfo { Name = "m", OnStartFailure = (ModuleFailurePolicy)value });

        Assert.Equal("value", exception.ParamName);
        Assert.Contains("ModuleInfo.OnStartFailure", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ModuleFailurePolicy.Fatal)]
    [InlineData(ModuleFailurePolicy.Degradable)]
    public void OnStartFailure_Defined_Kept(ModuleFailurePolicy policy)
    {
        var info = new ModuleInfo { Name = "m", OnStartFailure = policy };

        Assert.Equal(policy, info.OnStartFailure);
    }

    [Fact]
    public void With_InvalidValues_Throw()
    {
        var info = new ModuleInfo { Name = "m" };

        _ = Assert.Throws<ArgumentException>(() => info with { Name = "bad name" });
        _ = Assert.Throws<ArgumentException>(() => info with { DependsOn = ["ok", null!] });
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => info with { OnStartFailure = (ModuleFailurePolicy)(-1) });
    }

    [Fact]
    public void Equality_ComparesNameOrdinalPolicyAndListReference()
    {
        string[] dependsOn = ["core"];
        var info = new ModuleInfo { Name = "audio", DependsOn = dependsOn, OnStartFailure = ModuleFailurePolicy.Degradable };

        Assert.Equal(info, new ModuleInfo { Name = "audio", DependsOn = dependsOn, OnStartFailure = ModuleFailurePolicy.Degradable });
        Assert.NotEqual(info, info with { DependsOn = ["core"] });
        Assert.NotEqual(info, info with { Name = "Audio" });
        Assert.NotEqual(info, info with { OnStartFailure = ModuleFailurePolicy.Fatal });
    }

    [Fact]
    public void Equality_ListThatOverridesEquals_DecidesItself()
    {
        var info = new ModuleInfo { Name = "audio", DependsOn = new ValueList("core") };

        Assert.Equal(info, info with { DependsOn = new ValueList("core") });
        Assert.NotEqual(info, info with { DependsOn = new ValueList("render") });
    }

    // A list with value equality, as some immutable collection types have.
    private sealed class ValueList(params string[] items) : ReadOnlyCollection<string>(items)
    {
        public override bool Equals(object? obj) => obj is ValueList other && this.SequenceEqual(other);

        public override int GetHashCode() => Count;
    }
}
