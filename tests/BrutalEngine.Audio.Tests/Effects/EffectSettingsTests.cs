using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BrutalEngine.Audio.Effects;
using Xunit;

namespace BrutalEngine.Audio.Tests.Effects;

public sealed class EffectSettingsTests
{
    private const int Iterations = 1_000;

    // One value of each kind that is outside every field's range.
    private static readonly float[] _broken = [-100_000f, 100_000f, float.NaN, float.PositiveInfinity, float.NegativeInfinity];

    // Each record: its fields in declaration order, a value inside each field's range, and its check on given values.
    private static readonly Subject _filter = new(
        ["CutoffHz", "Q"],
        [440f, 2f],
        v => (new FilterSettings(v[0], v[1]).TryValidate(out string? field), field));

    private static readonly Subject _limiter = new(
        ["CeilingDb", "ReleaseMs"],
        [-3f, 50f],
        v => (new LimiterSettings(v[0], v[1]).TryValidate(out string? field), field));

    [Theory]
    [InlineData("CutoffHz", 10f, 20_000f)]
    [InlineData("Q", 0.1f, 10f)]
    public void Filter_Ranges(string field, float min, float max) => AssertRange(_filter, field, min, max);

    [Theory]
    [InlineData("CeilingDb", -12f, 0f)]
    [InlineData("ReleaseMs", 10f, 1_000f)]
    public void Limiter_Ranges(string field, float min, float max) => AssertRange(_limiter, field, min, max);

    // Every field with 0 as an edge of its range: negative zero is that edge too.
    [Theory]
    [InlineData("limiter", "CeilingDb")]
    public void NegativeZero_PassesWhereZeroIsAnEdge(string record, string field)
    {
        Subject subject = Find(record);

        Assert.Equal(new Verdict(-0f, Valid: true, Field: null), Check(subject, field, -0f));
    }

    // Each row breaks two neighbouring fields, in every mix of too low, too high and non-finite, so that a check in
    // another order, or one that looks for one kind of bad value first, names the second field in some mix.
    [Theory]
    [InlineData("filter", "CutoffHz", "Q")]
    [InlineData("limiter", "CeilingDb", "ReleaseMs")]
    public void SeveralInvalid_FirstReported(string record, string first, string second)
    {
        Subject subject = Find(record);
        foreach (float firstValue in _broken)
        {
            foreach (float secondValue in _broken)
            {
                float[] values = With(subject, With(subject, subject.Valid, first, firstValue), second, secondValue);

                Assert.Equal((firstValue, secondValue, (false, first)), (firstValue, secondValue, subject.Validate(values)));
            }
        }
    }

    [Fact]
    public void Default_IsNotValid()
    {
        Assert.False(default(FilterSettings).TryValidate(out string? filter));
        Assert.False(default(LimiterSettings).TryValidate(out string? limiter));

        Assert.Equal("CutoffHz", filter);
        Assert.Equal("ReleaseMs", limiter);
    }

    [Fact]
    public void Equality_AndDeconstruction()
    {
        FilterSettings filter = new(1f, 2f);
        (float cutoffHz, float q) = filter;
        Assert.Equal((1f, 2f), (cutoffHz, q));
        Assert.Equal((1f, 2f), (filter.CutoffHz, filter.Q));
        AssertEquality(filter, new FilterSettings(1f, 2f), [filter with { CutoffHz = 9f }, filter with { Q = 9f }]);

        LimiterSettings limiter = new(1f, 2f);
        (float ceilingDb, float limiterReleaseMs) = limiter;
        Assert.Equal((1f, 2f), (ceilingDb, limiterReleaseMs));
        Assert.Equal((1f, 2f), (limiter.CeilingDb, limiter.ReleaseMs));
        AssertEquality(limiter, new LimiterSettings(1f, 2f), [limiter with { CeilingDb = 9f }, limiter with { ReleaseMs = 9f }]);
    }

    [Fact]
    public void Constructor_ValuesOutOfRange_KeepsThemUnchecked()
    {
        foreach (float value in _broken)
        {
            FilterSettings filter = new(value, value);
            Assert.Equal((value, value), (filter.CutoffHz, filter.Q));

            LimiterSettings limiter = new(value, value);
            Assert.Equal((value, value), (limiter.CeilingDb, limiter.ReleaseMs));
        }
    }

    [Fact]
    public void TryValidate_DoesNotAllocate()
    {
        // Every record with every field valid, and with each field broken in turn: both results, and every field's name.
        List<(Subject Subject, float[] Values)> cases = [];
        foreach (Subject subject in (Subject[])[_filter, _limiter])
        {
            cases.Add((subject, subject.Valid));
            foreach (string field in subject.Fields)
            {
                cases.Add((subject, With(subject, subject.Valid, field, float.NaN)));
            }
        }

        (Subject Subject, float[] Values)[] measured = [.. cases];

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        _ = ValidateAll(measured, 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        (int valid, int invalid) = ValidateAll(measured, Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal((2 * Iterations, 4 * Iterations), (valid, invalid));
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Warm up the exact calls first, so first-use runtime work (the default equality comparers) isn't counted.
        long checksum = Exercise(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Valid, int Invalid) ValidateAll((Subject Subject, float[] Values)[] cases, int iterations)
    {
        int valid = 0;
        int invalid = 0;
        for (int i = 0; i < iterations; i++)
        {
            foreach ((Subject subject, float[] values) in cases)
            {
                (bool passed, string? field) = subject.Validate(values);
                valid += passed ? 1 : 0;
                invalid += field is { Length: > 0 } ? 1 : 0;
            }
        }

        return (valid, invalid);
    }

    /// <summary>
    /// Calls every public member of the records except <c>ToString</c> and <c>Equals(object)</c>, folding each result
    /// into a checksum so none is dropped.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int iterations)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            FilterSettings filter = new(i, 1f);
            FilterSettings otherFilter = filter with { CutoffHz = 3f, Q = 2f };
            (float a, float b) = otherFilter;
            checksum += (long)(filter.CutoffHz + filter.Q + a + b) + (filter.Equals(otherFilter) ? 1 : 2);
            checksum += filter == otherFilter || filter != otherFilter ? filter.GetHashCode() : 0;

            LimiterSettings limiter = new(i, 1f);
            LimiterSettings otherLimiter = limiter with { CeilingDb = 3f, ReleaseMs = 2f };
            (a, b) = otherLimiter;
            checksum += (long)(limiter.CeilingDb + limiter.ReleaseMs + a + b) + (limiter.Equals(otherLimiter) ? 1 : 2);
            checksum += limiter == otherLimiter || limiter != otherLimiter ? limiter.GetHashCode() : 0;
        }

        return checksum;
    }

    /// <summary>
    /// Asserts that a field accepts both edges of its range and the next float inside each, and refuses the next float
    /// outside each and every non-finite value, naming the field. Every other field is valid, so only this one can fail.
    /// </summary>
    private static void AssertRange(Subject subject, string field, float min, float max)
    {
        foreach (float inside in (float[])[min, MathF.BitIncrement(min), MathF.BitDecrement(max), max])
        {
            Assert.Equal(new Verdict(inside, Valid: true, Field: null), Check(subject, field, inside));
        }

        foreach (float outside in (float[])[MathF.BitDecrement(min), MathF.BitIncrement(max), .. _broken])
        {
            Assert.Equal(new Verdict(outside, Valid: false, field), Check(subject, field, outside));
        }
    }

    private static void AssertEquality<T>(T value, T same, T[] changed)
        where T : struct, IEquatable<T>
    {
        Assert.True(value.Equals(same));
        Assert.Equal(value.GetHashCode(), same.GetHashCode());

        // One changed field is enough to make two values unequal.
        foreach (T other in changed)
        {
            Assert.False(value.Equals(other), $"{value} equals {other}.");
        }
    }

    /// <summary>Checks a record whose fields are all valid except <paramref name="field"/>, which holds the value.</summary>
    private static Verdict Check(Subject subject, string field, float value)
    {
        (bool valid, string? reported) = subject.Validate(With(subject, subject.Valid, field, value));
        return new Verdict(value, valid, reported);
    }

    private static float[] With(Subject subject, float[] values, string field, float value)
    {
        int index = Array.IndexOf(subject.Fields, field);
        Assert.True(index >= 0, $"No field {field}.");
        float[] changed = [.. values];
        changed[index] = value;
        return changed;
    }

    private static Subject Find(string record) => record switch
    {
        "filter" => _filter,
        "limiter" => _limiter,
        _ => throw new ArgumentOutOfRangeException(nameof(record), record, "No such record."),
    };

    /// <summary>What a check said about a value, with the value so that a failed assertion shows it.</summary>
    private readonly record struct Verdict(float Value, bool Valid, string? Field);

    private sealed record Subject(string[] Fields, float[] Valid, Func<float[], (bool Valid, string? Field)> Validate);
}
