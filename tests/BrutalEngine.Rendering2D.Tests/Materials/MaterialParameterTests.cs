using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using BrutalEngine.Rendering2D.Materials;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

public sealed class MaterialParameterTests
{
    // Every allowed character once, and '_' twice: 64 characters.
    private const string LongestName = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789__";

    // 2^24, an Int's largest magnitude, and the next float after it: 16,777,217 has no float of its own and rounds to 2^24.
    private const float MaxInt = 16_777_216f;
    private const float PastMaxInt = 16_777_218f;

    [Theory]
    [InlineData(MaterialParameterType.Float, 0)]
    [InlineData(MaterialParameterType.Float2, 0)]
    [InlineData(MaterialParameterType.Float2, 1)]
    [InlineData(MaterialParameterType.Float4, 0)]
    [InlineData(MaterialParameterType.Float4, 1)]
    [InlineData(MaterialParameterType.Float4, 2)]
    [InlineData(MaterialParameterType.Float4, 3)]
    [InlineData(MaterialParameterType.Color, 0)]
    [InlineData(MaterialParameterType.Color, 1)]
    [InlineData(MaterialParameterType.Color, 2)]
    [InlineData(MaterialParameterType.Color, 3)]
    [InlineData(MaterialParameterType.Int, 0)]
    public void Values_InsideAndOutside(MaterialParameterType type, int component)
    {
        MaterialParameter2D parameter = Valid(type);

        // The nearest float outside each limit; for an Int the nearest whole number, so that only the limit is broken.
        (float below, float above) = type == MaterialParameterType.Int
            ? (parameter.Min - 1f, parameter.Max + 1f)
            : (MathF.BitDecrement(parameter.Min), MathF.BitIncrement(parameter.Max));

        Assert.Null(Problem(With(parameter, component, parameter.Min)));
        Assert.Null(Problem(With(parameter, component, parameter.Max)));
        float[] outside = [below, above, float.NaN, float.NegativeInfinity, float.PositiveInfinity];
        Assert.All(outside, value => Assert.Equal(
            string.Create(
                CultureInfo.InvariantCulture,
                $"amount: {"xyzw"[component]} is {value}, but must be from {parameter.Min} to {parameter.Max}."),
            Problem(With(parameter, component, value))));
    }

    // Each row: the name, the type, the value's four components, Min and Max; then how the problem starts, or null when
    // the parameter is valid.
    [Theory]
    [InlineData("", MaterialParameterType.Float, 0f, 0f, 0f, 0f, 0f, 1f, "(no name): the name must be ")]
    [InlineData("a", MaterialParameterType.Float, 0f, 0f, 0f, 0f, 0f, 1f, null)]
    [InlineData(LongestName, MaterialParameterType.Float, 0f, 0f, 0f, 0f, 0f, 1f, null)]
    [InlineData(LongestName + "a", MaterialParameterType.Float, 0f, 0f, 0f, 0f, 0f, 1f, LongestName + "...: the name must be ")]
    [InlineData("a-b", MaterialParameterType.Float, 0f, 0f, 0f, 0f, 0f, 1f, "a-b: the name must be ")]
    [InlineData("é", MaterialParameterType.Float, 0f, 0f, 0f, 0f, 0f, 1f, "\\u00E9: the name must be ")]
    [InlineData("p", (MaterialParameterType)(-1), 0f, 0f, 0f, 0f, 0f, 1f, "p: -1 is not a ")]
    [InlineData("p", (MaterialParameterType)5, 0f, 0f, 0f, 0f, 0f, 1f, "p: 5 is not a ")]
    [InlineData("p", MaterialParameterType.Float, 0f, 0f, 0f, 0f, float.NaN, 1f, "p: Min is NaN and Max is 1, but both must be finite")]
    [InlineData("p", MaterialParameterType.Float, 0f, 0f, 0f, 0f, 0f, float.NaN, "p: Min is 0 and Max is NaN, but both must be finite")]
    [InlineData("p", MaterialParameterType.Float, 0f, 0f, 0f, 0f, float.NegativeInfinity, 1f, "p: Min is -Infinity and Max is 1, but both must be finite")]
    [InlineData("p", MaterialParameterType.Float, 0f, 0f, 0f, 0f, 0f, float.PositiveInfinity, "p: Min is 0 and Max is Infinity, but both must be finite")]
    [InlineData("p", MaterialParameterType.Float, 1.5f, 0f, 0f, 0f, 2f, 1f, "p: Min is 2 and Max is 1, but Min must not be above Max")]
    [InlineData("p", MaterialParameterType.Float, 2f, 0f, 0f, 0f, 2f, 2f, null)]
    [InlineData("p", MaterialParameterType.Color, 0.5f, 0.5f, 0.5f, 0.5f, 0.25f, 1f, "p: Min is 0.25 and Max is 1, but a Color's are 0 and 1")]
    [InlineData("p", MaterialParameterType.Color, 0.5f, 0.5f, 0.5f, 0.5f, 0f, 2f, "p: Min is 0 and Max is 2, but a Color's are 0 and 1")]
    [InlineData("p", MaterialParameterType.Int, 1f, 0f, 0f, 0f, 0.5f, 2f, "p: Min is 0.5 and Max is 2, but an Int's must be whole numbers")]
    [InlineData("p", MaterialParameterType.Int, 1f, 0f, 0f, 0f, 0f, 2.5f, "p: Min is 0 and Max is 2.5, but an Int's must be whole numbers")]
    [InlineData("p", MaterialParameterType.Int, MaxInt, 0f, 0f, 0f, -MaxInt, MaxInt, null)]
    [InlineData("p", MaterialParameterType.Int, -MaxInt, 0f, 0f, 0f, -MaxInt, MaxInt, null)]
    [InlineData("p", MaterialParameterType.Int, 0f, 0f, 0f, 0f, -PastMaxInt, MaxInt, "p: Min is -16777218 and Max is 16777216, but an Int's must be whole numbers")]
    [InlineData("p", MaterialParameterType.Int, 0f, 0f, 0f, 0f, 0f, PastMaxInt, "p: Min is 0 and Max is 16777218, but an Int's must be whole numbers")]
    [InlineData("p", MaterialParameterType.Int, PastMaxInt, 0f, 0f, 0f, 0f, MaxInt, "p: x is 16777218, but must be from 0 to 16777216")]
    [InlineData("p", MaterialParameterType.Int, 0.5f, 0f, 0f, 0f, 0f, 1f, "p: x is 0.5, but must be a whole number")]
    [InlineData("p", MaterialParameterType.Float, 0f, 1f, 0f, 0f, 0f, 1f, "p: y is 1, but must be 0")]
    [InlineData("p", MaterialParameterType.Float, 0f, 0f, 0f, 1f, 0f, 1f, "p: w is 1, but must be 0")]
    [InlineData("p", MaterialParameterType.Float2, 0f, 0f, 1f, 0f, 0f, 1f, "p: z is 1, but must be 0")]
    [InlineData("p", MaterialParameterType.Float2, 0f, 0f, 0f, float.NaN, 0f, 1f, "p: w is NaN, but must be 0")]
    [InlineData("p", MaterialParameterType.Int, 0f, 1f, 0f, 0f, 0f, 1f, "p: y is 1, but must be 0")]

    // An unused component is 0 of either sign, and 0 even where the limits leave 0 out.
    [InlineData("p", MaterialParameterType.Float2, 3f, 3f, -0f, -0f, 2f, 4f, null)]
    public void Rules_BothSides(string name, MaterialParameterType type, float x, float y, float z, float w, float min, float max, string? problem)
    {
        MaterialParameter2D parameter = new() { Name = name, Type = type, Value = new Vector4(x, y, z, w), Min = min, Max = max };

        Assert.Equal(problem is null, parameter.TryValidate(out string? actual));
        if (problem is null)
        {
            Assert.Null(actual);
        }
        else
        {
            Assert.StartsWith(problem, actual, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FirstRuleIsReported()
    {
        const MaterialParameterType Undefined = (MaterialParameterType)5;
        MaterialParameter2D number = Valid(MaterialParameterType.Float2);
        MaterialParameter2D color = Valid(MaterialParameterType.Color);
        MaterialParameter2D whole = Valid(MaterialParameterType.Int);

        // Each parameter breaks two rules that follow each other in the documented order.
        (MaterialParameter2D Parameter, string Problem)[] rows =
        [
            (number with { Name = "a-b", Type = Undefined }, "a-b: the name "),
            (number with { Type = Undefined, Max = float.NaN }, "amount: 5 is not "),
            (color with { Max = float.NaN }, "amount: Min is 0 and Max is NaN, but both must be finite"),
            (number with { Min = float.PositiveInfinity, Max = 1f }, "amount: Min is Infinity and Max is 1, but both must be finite"),
            (color with { Min = 2f }, "amount: Min is 2 and Max is 1, but Min must not be above Max"),
            (whole with { Min = 5.5f }, "amount: Min is 5.5 and Max is 5, but Min must not be above Max"),
            (With(color with { Max = 2f }, 0, 3f), "amount: Min is 0 and Max is 2, but a Color's are"),
            (With(whole with { Max = 1.5f }, 0, 3f), "amount: Min is -3 and Max is 1.5, but an Int's must be"),
            (With(whole, 0, 5.5f), "amount: x is 5.5, but must be from "),
            (With(With(number, 0, 8f), 1, 9f), "amount: x is 8, but must be from "),
            (With(With(number, 1, 9f), 2, 1f), "amount: y is 9, but must be from "),
        ];

        Assert.All(rows, row => Assert.StartsWith(row.Problem, Problem(row.Parameter), StringComparison.Ordinal));
    }

    [Fact]
    public void Name_TakesOnlyAsciiLettersDigitsAndUnderscores()
    {
        // Every char in turn, as the last of 64, so that the check has to read the whole name.
        string prefix = new('a', 63);
        StringBuilder accepted = new();
        for (int c = 0; c <= char.MaxValue; c++)
        {
            if (new MaterialParameter2D { Name = prefix + (char)c }.TryValidate(out _))
            {
                accepted.Append((char)c);
            }
        }

        Assert.Equal("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz", accepted.ToString());
    }

    [Fact]
    public void BadName_IsCutAndEscaped()
    {
        const string Rule = ": the name must be 1 to 64 ASCII letters, digits or underscores.";
        MaterialParameter2D parameter = Valid(MaterialParameterType.Float);

        // 300 characters: the first 64 are kept, and the line break is one of them.
        string name = "a\n" + new string('b', 298);
        Assert.Equal("a\\u000A" + new string('b', 62) + "..." + Rule, Problem(parameter with { Name = name }));

        // 64 characters are kept whole.
        string longest = new string('b', 63) + "-";
        Assert.Equal(longest + Rule, Problem(parameter with { Name = longest }));

        // Everything but printable ASCII is escaped: DEL, a line separator, a right-to-left override, half a pair.
        Assert.Equal(" \\u007F~\\u2028\\u202E\\uD83D" + Rule, Problem(parameter with { Name = " \u007F~\u2028\u202E\uD83D" }));
    }

    [Fact]
    public void Problems_IgnoreTheCulture()
    {
        MaterialParameter2D number = Valid(MaterialParameterType.Float2);
        MaterialParameter2D[] invalid =
        [
            number with { Type = (MaterialParameterType)(-1) },
            number with { Min = -0.5f, Max = -1.5f },
            With(number, 0, -1.5f),
            With(number, 3, -1.5f),
        ];
        string?[] expected = [.. invalid.Select(Problem)];

        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            Assert.Equal(expected, invalid.Select(Problem));
            Assert.All(expected, problem => Assert.Contains("-1", problem, StringComparison.Ordinal));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(MaterialParameterType.Float, 1)]
    [InlineData(MaterialParameterType.Float2, 2)]
    [InlineData(MaterialParameterType.Float4, 4)]
    [InlineData(MaterialParameterType.Color, 4)]
    [InlineData(MaterialParameterType.Int, 1)]
    [InlineData((MaterialParameterType)(-1), null)]
    [InlineData((MaterialParameterType)5, null)]
    public void ComponentCount(MaterialParameterType type, int? expected)
    {
        if (expected is null)
        {
            Assert.Throws<ArgumentOutOfRangeException>(nameof(type), () => MaterialParameter2D.ComponentCount(type));
        }
        else
        {
            Assert.Equal(expected, MaterialParameter2D.ComponentCount(type));
        }
    }

    [Fact]
    public void TryValidate_DoesNotAllocate()
    {
        MaterialParameter2D[] parameters = [.. Enum.GetValues<MaterialParameterType>().Select(Valid)];

        // Warm-up: the measured call once, so first-use runtime work stays outside the window.
        _ = CountValid(parameters, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        int valid = CountValid(parameters, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(5_000, valid);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CountValid(MaterialParameter2D[] parameters, int rounds)
    {
        int valid = 0;
        for (int i = 0; i < rounds; i++)
        {
            foreach (MaterialParameter2D parameter in parameters)
            {
                valid += parameter.TryValidate(out _) && MaterialParameter2D.ComponentCount(parameter.Type) > 0 ? 1 : 0;
            }
        }

        return valid;
    }

    // A valid parameter of each type, whose components all differ and lie inside its limits.
    private static MaterialParameter2D Valid(MaterialParameterType type)
    {
        (Vector4 value, float min, float max) = type switch
        {
            MaterialParameterType.Float => (new Vector4(0.5f, 0f, 0f, 0f), -1f, 2f),
            MaterialParameterType.Float2 => (new Vector4(0.5f, 1.5f, 0f, 0f), -1f, 2f),
            MaterialParameterType.Float4 => (new Vector4(0.5f, 1.5f, -0.5f, 1f), -1f, 2f),
            MaterialParameterType.Color => (new Vector4(0.25f, 0.5f, 0.75f, 1f), 0f, 1f),
            MaterialParameterType.Int => (new Vector4(2f, 0f, 0f, 0f), -3f, 5f),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
        return new() { Name = "amount", Type = type, Value = value, Min = min, Max = max };
    }

    private static MaterialParameter2D With(MaterialParameter2D parameter, int component, float value) =>
        parameter with { Value = parameter.Value.WithElement(component, value) };

    private static string? Problem(MaterialParameter2D parameter)
    {
        Assert.Equal(parameter.TryValidate(out string? problem), problem is null);
        return problem;
    }
}
