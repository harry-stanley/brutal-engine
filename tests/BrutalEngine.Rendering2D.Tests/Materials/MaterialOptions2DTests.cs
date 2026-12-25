using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Tests.Rendering;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>The options of a material and their check (docs/design/rendering2d-materials.md, section 1).</summary>
public sealed class MaterialOptions2DTests
{
    private const string Id = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";

    // The mistakes, in the order they count: each breaks one rule of otherwise valid options of the kind in its name.
    private static readonly (string Name, Func<MaterialOptions2D, Row, MaterialOptions2D> Break, Type Exception, string Message)[] _mistakes =
    [
        ("custom: null Name", (o, _) => o with { Name = null! }, typeof(ArgumentNullException), "MaterialOptions2D.Name must not be null."),
        ("custom: null EntryPoint", (o, _) => o with { EntryPoint = null! }, typeof(ArgumentNullException), "MaterialOptions2D.EntryPoint must not be null."),
        ("custom: null Parameters", (o, _) => o with { Parameters = null! }, typeof(ArgumentNullException), "MaterialOptions2D.Parameters must not be null."),
        ("custom: null Textures", (o, _) => o with { Textures = null! }, typeof(ArgumentNullException), "MaterialOptions2D.Textures must not be null."),
        ("custom: empty Name", (o, _) => o with { Name = "" }, typeof(ArgumentException), "MaterialOptions2D.Name is '', but it must be 1 to 64 characters, none of them a control character."),
        ("custom: Kind", (o, _) => o with { Kind = (MaterialKind)3 }, typeof(ArgumentOutOfRangeException), "MaterialOptions2D.Kind must be a defined MaterialKind."),
        ("custom: Blend", (o, _) => o with { Blend = (MaterialBlend)3 }, typeof(ArgumentOutOfRangeException), "MaterialOptions2D.Blend must be a defined MaterialBlend."),
        ("custom: Filter", (o, _) => o with { Filter = (Filter)2 }, typeof(ArgumentOutOfRangeException), "MaterialOptions2D.Filter must be a defined Filter."),
        ("custom: no Shader", (o, _) => o with { Shader = null }, typeof(ArgumentException), "MaterialOptions2D.Shader is missing, but a custom material needs one."),
        ("custom: disposed Shader", (o, row) => o with { Shader = row.Disposed }, typeof(ObjectDisposedException), "MaterialOptions2D.Shader 'go\\u000Ane' is disposed."),
        ("custom: another set's Shader", (o, row) => o with { Shader = row.Foreign }, typeof(ArgumentException), "MaterialOptions2D.Shader 'for\\u000Aeign' wasn't made by this material set."),
        ("custom: empty EntryPoint", (o, _) => o with { EntryPoint = "" }, typeof(ArgumentException), "MaterialOptions2D.EntryPoint has 0 characters, but a custom material needs 1 to 64."),
        ("text: Blend", (o, _) => o with { Blend = (MaterialBlend)3 }, typeof(ArgumentOutOfRangeException), "MaterialOptions2D.Blend must be a defined MaterialBlend."),
        ("text: Filter", (o, _) => o with { Filter = (Filter)2 }, typeof(ArgumentOutOfRangeException), "MaterialOptions2D.Filter must be a defined Filter."),
        ("text: a Shader", (o, row) => o with { Shader = row.Disposed }, typeof(ArgumentException), "MaterialOptions2D.Shader is set, but only a custom material can have one."),
        ("text: an EntryPoint", (o, _) => o with { EntryPoint = "main" }, typeof(ArgumentException), "MaterialOptions2D.EntryPoint is set, but only a custom material can have one."),
        ("text: a texture", (o, _) => o with { Textures = [new() { Name = "noise" }] }, typeof(ArgumentException), "MaterialOptions2D.Textures isn't empty, but only a custom material can have textures."),
        ("custom: 17 parameters", (o, _) => o with { Parameters = [.. Enumerable.Range(0, 17).Select(i => Number(i < 16 ? $"p{i}" : ""))] }, typeof(ArgumentException), "MaterialOptions2D.Parameters has 17 entries, but at most 16 are allowed."),
        ("custom: a parameter's value", (o, _) => o with { Parameters = [Number("fine"), Number("off") with { Value = new Vector4(2f) }] }, typeof(ArgumentException), "MaterialOptions2D.Parameters[1]: off: x is 2, but must be from 0 to 1."),
        ("custom: a parameter twice, with a bad value", (o, _) => o with { Parameters = [Number("a"), Number("a") with { Value = new Vector4(2f) }] }, typeof(ArgumentException), "MaterialOptions2D.Parameters[1]: a: x is 2, but must be from 0 to 1."),
        ("custom: a parameter twice", (o, _) => o with { Parameters = [Number("a"), Number("b"), Number("a"), Number("")] }, typeof(ArgumentException), "MaterialOptions2D.Parameters[2]: Parameter2 Name is also Parameter0's, expected another."),
        ("text: 17 parameters", (o, _) => o with { Parameters = [.. Enumerable.Repeat(Softness, 17)] }, typeof(ArgumentException), "MaterialOptions2D.Parameters has 17 entries, but at most 16 are allowed."),
        ("text: a parameter's value", (o, _) => o with { Parameters = [Softness with { Value = new Vector4(2f) }] }, typeof(ArgumentException), "MaterialOptions2D.Parameters[0]: softness: x is 2, but must be from 0 to 0.25."),
        ("text: a foreign parameter", (o, _) => o with { Parameters = [Softness, Number("glow")] }, typeof(ArgumentException), "MaterialOptions2D.Parameters[1]: Parameter1 Name isn't one of a SdfText material's parameters, expected softness, dilate, outlineWidth, outlineColor, shadowOffset, shadowSoftness, shadowColor."),
        ("text: another type twice", (o, _) => o with { Parameters = [Softness, Softness with { Type = MaterialParameterType.Float2 }] }, typeof(ArgumentException), "MaterialOptions2D.Parameters[1]: Parameter1 Name is also Parameter0's, expected another."),
        ("text: another type", (o, _) => o with { Parameters = [Softness with { Type = MaterialParameterType.Float2 }] }, typeof(ArgumentException), "MaterialOptions2D.Parameters[0]: Parameter0 Type 1, expected 0 (Float) for softness."),
        ("text: another range", (o, _) => o with { Parameters = [Softness with { Max = 0.5f }, Number("")] }, typeof(ArgumentException), "MaterialOptions2D.Parameters[0]: Parameter0 Min 0 and Max 0.5, expected 0 and 0.25 for softness."),
        ("custom: 5 textures", (o, _) => o with { Textures = [.. Enumerable.Range(0, 5).Select(i => new MaterialTextureEntry { Name = i < 4 ? $"t{i}" : "" })] }, typeof(ArgumentException), "MaterialOptions2D.Textures has 5 entries, but at most 4 are allowed."),
        ("custom: a texture without a name", (o, row) => o with { Textures = [row.White, row.White with { Name = "", Path = "a.png" }] }, typeof(ArgumentException), "MaterialOptions2D.Textures[1] has no name."),
        ("custom: a texture twice", (o, row) => o with { Textures = [row.White, row.White with { Path = "a.png" }] }, typeof(ArgumentException), "MaterialOptions2D.Textures[1]: Texture1 Name is also Texture0's, expected another."),
        ("custom: a texture's path", (o, row) => o with { Textures = [row.White, row.White with { Name = "b\n", Path = "a.png", Id = AssetId.Parse(Id) }] }, typeof(ArgumentException), "MaterialOptions2D.Textures[1] 'b\\u000A' has a path, but paths are only for material source files."),
        ("custom: an id and a view", (o, row) => o with { Textures = [row.White, row.White with { Name = "b\n", Id = AssetId.Parse(Id) }] }, typeof(ArgumentException), "MaterialOptions2D.Textures[1] 'b\\u000A' has an id and a view, but only one of them is allowed."),
        ("custom: an id", (o, _) => o with { Textures = [new() { Name = "b\n", Id = AssetId.Parse(Id) }, new()] }, typeof(ArgumentException), "MaterialOptions2D.Textures[0] 'b\\u000A' has an asset's id, but the material set has no asset database."),
    ];

    private static MaterialParameter2D Softness => new() { Name = "softness", Max = 0.25f };

    public static TheoryData<string> Names => [.. _mistakes.Select(mistake => mistake.Name)];

    // Each mistake with each one in the option that is checked next, for the same kind of material.
    public static TheoryData<string, string> Pairs
    {
        get
        {
            TheoryData<string, string> pairs = [];
            foreach (string kind in (string[])["custom", "text"])
            {
                string[] names = [.. _mistakes.Select(mistake => mistake.Name).Where(name => name.StartsWith(kind, StringComparison.Ordinal))];
                for (int i = 0; i < names.Length; i++)
                {
                    string? next = null;
                    for (int j = i + 1; j < names.Length && (next is null || Option(names[j]) == next || Option(names[j]) == Option(names[i])); j++)
                    {
                        if (Option(names[j]) != Option(names[i]))
                        {
                            next = Option(names[j]);
                            pairs.Add(names[i], names[j]);
                        }
                    }
                }
            }

            return pairs;
        }
    }

    [Fact]
    public void Defaults()
    {
        MaterialOptions2D options = new() { Kind = MaterialKind.SdfText };

        Assert.Equal((MaterialKind.SdfText, null, "", MaterialBlend.PremultipliedAlpha), (options.Kind, options.Shader, options.EntryPoint, options.Blend));
        Assert.Equal((Filter.Linear, "Material"), (options.Filter, options.Name));
        Assert.Empty(options.Parameters);
        Assert.Empty(options.Textures);

        // The lists compare by reference.
        MaterialParameter2D[] list = [Softness];
        Assert.Equal(options with { Parameters = list }, options with { Parameters = list });
        Assert.NotEqual(options with { Parameters = list }, options with { Parameters = [Softness] });
        Assert.NotEqual(options, options with { Filter = Filter.Nearest });
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Mistakes(string mistake)
    {
        using RendererRig rig = new();
        Row row = new(rig);
        (_, Func<MaterialOptions2D, Row, MaterialOptions2D> change, Type exception, string message) = Find(mistake);
        MaterialOptions2D options = mistake.StartsWith("text", StringComparison.Ordinal) ? row.Text : row.Custom;
        Assert.False(row.Set.Add(options).Handle.IsDefault);

        AssertThrows(row, change(options, row), exception, message);

        // Nothing is kept, and the next material gets the next handle.
        Assert.Equal((1, new MaterialHandle(2, 1)), (row.Set.Table.Count, row.Set.Add(options).Handle));
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void FirstMistake_Counts(string first, string second)
    {
        using RendererRig rig = new();
        Row row = new(rig);
        (_, Func<MaterialOptions2D, Row, MaterialOptions2D> change, Type exception, string message) = Find(first);
        MaterialOptions2D options = first.StartsWith("text", StringComparison.Ordinal) ? row.Text : row.Custom;

        AssertThrows(row, change(Find(second).Break(options, row), row), exception, message);
    }

    // The first and the last value that each rule allows, and the ones beside them.
    [Theory]
    [InlineData("Name", 1, true)]
    [InlineData("Name", 64, true)]
    [InlineData("Name", 65, false)]
    [InlineData("Name with", 0x0000, false)]
    [InlineData("Name with", 0x001F, false)]
    [InlineData("Name with", 0x0020, true)]
    [InlineData("Name with", 0x007F, false)]
    [InlineData("Name with", 0x0085, false)]
    [InlineData("Name with", 0x00A0, true)]
    [InlineData("EntryPoint", 1, true)]
    [InlineData("EntryPoint", 64, true)]
    [InlineData("EntryPoint", 65, false)]
    [InlineData("Kind", -1, false)]
    [InlineData("Blend", -1, false)]
    [InlineData("Blend", 0, true)]
    [InlineData("Blend", 1, true)]
    [InlineData("Blend", 2, true)]
    [InlineData("Filter", -1, false)]
    [InlineData("Filter", 0, true)]
    [InlineData("Filter", 1, true)]
    [InlineData("Parameters", 0, true)]
    [InlineData("Parameters", 16, true)]
    [InlineData("Textures", 0, true)]
    [InlineData("Textures", 4, true)]
    public void Limits_BelongToTheRange(string option, int value, bool isAllowed)
    {
        using RendererRig rig = new();
        Row row = new(rig);
        MaterialOptions2D options = option switch
        {
            "Name" => row.Custom with { Name = new string('n', value) },
            "Name with" => row.Custom with { Name = $"a{(char)value}b" },
            "EntryPoint" => row.Custom with { EntryPoint = new string('e', value) },
            "Kind" => row.Custom with { Kind = (MaterialKind)value },
            "Blend" => row.Custom with { Blend = (MaterialBlend)value },
            "Filter" => row.Custom with { Filter = (Filter)value },
            "Parameters" => row.Custom with { Parameters = [.. Enumerable.Range(0, value).Select(i => Number($"p{i}"))] },
            _ => row.Custom with { Textures = [.. Enumerable.Range(0, value).Select(i => row.White with { Name = $"t{i}" })] },
        };

        var thrown = Record.Exception(() => row.Set.Add(options)) as ArgumentException;

        Assert.Equal((isAllowed, isAllowed ? 1 : 0), (thrown is null, row.Set.Table.Count));
        if (thrown is ArgumentOutOfRangeException range)
        {
            Assert.Equal(value, Convert.ToInt32(range.ActualValue, CultureInfo.InvariantCulture));
        }

        // On one line and cut short, whatever the name holds.
        string shown = option == "Name with" ? $"'a\\u{value:X4}b'" : option == "Name" ? $"'{new string('n', 64)}...'" : "";
        Assert.Contains(isAllowed ? "" : $"MaterialOptions2D.{option.Split(' ')[0]}", thrown?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains(isAllowed ? "" : shown, thrown?.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void Shader_BelongsToTheSetAndItsThread()
    {
        using RendererRig rig = new();
        Row row = new(rig);
        Shader2D none = Row.NewShader("none", null);
        AssertThrows(row, row.Custom with { Shader = none }, typeof(ArgumentException), "MaterialOptions2D.Shader 'none' wasn't made by this material set.");

        // A shader of another thread says so itself.
        Shader2D? elsewhere = null;
        Thread thread = new(() => elsewhere = Row.NewShader("elsewhere", null));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        Assert.Equal("Shader2D.IsDisposed", Assert.Throws<WrongThreadException>(() => row.Set.Add(row.Custom with { Shader = elsewhere })).ApiName);
        Assert.Throws<ArgumentNullException>("options", () => row.Set.Add(null!));
        Assert.Equal(0, row.Set.Table.Count);
    }

    private static void AssertThrows(Row row, MaterialOptions2D options, Type exception, string message)
    {
        Exception? thrown = Record.Exception(() => row.Set.Add(options));

        Assert.IsType(exception, thrown);
        Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
        Assert.Equal(thrown is ArgumentException ? "options" : typeof(Shader2D).FullName, (thrown as ArgumentException)?.ParamName ?? ((ObjectDisposedException)thrown).ObjectName);
    }

    // The option that a mistake is in: a second mistake in the same one would replace the first.
    private static string Option(string mistake)
    {
        string message = Find(mistake).Message["MaterialOptions2D.".Length..];
        return message[..message.AsSpan().IndexOfAny(" [")];
    }

    private static (string Name, Func<MaterialOptions2D, Row, MaterialOptions2D> Break, Type Exception, string Message) Find(string mistake) =>
        _mistakes.Single(each => each.Name == mistake);

    private static MaterialParameter2D Number(string name) => new() { Name = name, Max = 1f };

    /// <summary>A set with what the options of a row need.</summary>
    internal sealed class Row
    {
        public Row(RendererRig rig)
        {
            Set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Renderer }).Value;
            Disposed = NewShader("go\nne", null);
            Disposed.Dispose();
            Foreign = NewShader("for\neign", MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = rig.Create(rig.Options).Value }).Value);
            White = new MaterialTextureEntry { Name = "noise", View = rig.Renderer.WhiteTexture };
            Custom = new MaterialOptions2D
            {
                Kind = MaterialKind.Custom,
                Shader = NewShader("dissolve", Set),
                EntryPoint = "main",
                Parameters = [Number("edge")],
                Textures = [White],
            };
            Text = new MaterialOptions2D { Kind = MaterialKind.SdfText, Parameters = [Softness] };
        }

        public MaterialSet2D Set { get; }

        public Shader2D Disposed { get; }

        public Shader2D Foreign { get; }

        public MaterialTextureEntry White { get; }

        public MaterialOptions2D Custom { get; }

        public MaterialOptions2D Text { get; }

        public static Shader2D NewShader(string name, MaterialSet2D? set) => new(name, [], [], 0, ShaderStages.None, set);
    }
}
