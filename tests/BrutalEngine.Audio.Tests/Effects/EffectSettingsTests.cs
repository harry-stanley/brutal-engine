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

    private static readonly Subject _reverb = new(
        ["RoomSize", "Damping", "Wet", "Dry", "Width"],
        [0.2f, 0.3f, 0.4f, 0.6f, 0.7f],
        v => (new ReverbSettings(v[0], v[1], v[2], v[3], v[4]).TryValidate(out string? field), field));

    private static readonly Subject _compressor = new(
        ["ThresholdDb", "Ratio", "AttackMs", "ReleaseMs", "MakeupDb"],
        [-24f, 3f, 5f, 250f, 6f],
        v => (new CompressorSettings(v[0], v[1], v[2], v[3], v[4]).TryValidate(out string? field), field));

    private static readonly Subject _limiter = new(
        ["CeilingDb", "ReleaseMs"],
        [-3f, 50f],
        v => (new LimiterSettings(v[0], v[1]).TryValidate(out string? field), field));

    [Theory]
    [InlineData("CutoffHz", 10f, 20_000f)]
    [InlineData("Q", 0.1f, 10f)]
    public void Filter_Ranges(string field, float min, float max) => AssertRange(_filter, field, min, max);

    [Theory]
    [InlineData("RoomSize", 0f, 1f)]
    [InlineData("Damping", 0f, 1f)]
    [InlineData("Wet", 0f, 1f)]
    [InlineData("Dry", 0f, 1f)]
    [InlineData("Width", 0f, 1f)]
    public void Reverb_Ranges(string field, float min, float max) => AssertRange(_reverb, field, min, max);

    [Theory]
    [InlineData("ThresholdDb", -60f, 0f)]
    [InlineData("Ratio", 1f, 20f)]
    [InlineData("AttackMs", 0.1f, 100f)]
    [InlineData("ReleaseMs", 10f, 2_000f)]
    [InlineData("MakeupDb", 0f, 24f)]
    public void Compressor_Ranges(string field, float min, float max) => AssertRange(_compressor, field, min, max);

    [Theory]
    [InlineData("CeilingDb", -12f, 0f)]
    [InlineData("ReleaseMs", 10f, 1_000f)]
    public void Limiter_Ranges(string field, float min, float max) => AssertRange(_limiter, field, min, max);

    // Every field with 0 as an edge of its range: negative zero is that edge too.
    [Theory]
    [InlineData("reverb", "RoomSize")]
    [InlineData("reverb", "Damping")]
    [InlineData("reverb", "Wet")]
    [InlineData("reverb", "Dry")]
    [InlineData("reverb", "Width")]
    [InlineData("compressor", "ThresholdDb")]
    [InlineData("compressor", "MakeupDb")]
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
    [InlineData("reverb", "RoomSize", "Damping")]
    [InlineData("reverb", "Damping", "Wet")]
    [InlineData("reverb", "Wet", "Dry")]
    [InlineData("reverb", "Dry", "Width")]
    [InlineData("compressor", "ThresholdDb", "Ratio")]
    [InlineData("compressor", "Ratio", "AttackMs")]
    [InlineData("compressor", "AttackMs", "ReleaseMs")]
    [InlineData("compressor", "ReleaseMs", "MakeupDb")]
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
    public void Default_OnlyReverbIsValid()
    {
        Assert.False(default(FilterSettings).TryValidate(out string? filter));
        Assert.False(default(CompressorSettings).TryValidate(out string? compressor));
        Assert.False(default(LimiterSettings).TryValidate(out string? limiter));
        Assert.True(default(ReverbSettings).TryValidate(out string? reverb));

        Assert.Equal("CutoffHz", filter);
        Assert.Equal("Ratio", compressor);
        Assert.Equal("ReleaseMs", limiter);
        Assert.Null(reverb);

        // The compressor's other bad zeros, once the ones before them are put right.
        Assert.False((default(CompressorSettings) with { Ratio = 3f }).TryValidate(out string? attack));
        Assert.False((default(CompressorSettings) with { Ratio = 3f, AttackMs = 5f }).TryValidate(out string? release));
        Assert.Equal("AttackMs", attack);
        Assert.Equal("ReleaseMs", release);

        // The default reverb is silent.
        Assert.Equal((0f, 0f), (default(ReverbSettings).Wet, default(ReverbSettings).Dry));
    }

    [Fact]
    public void Equality_AndDeconstruction()
    {
        FilterSettings filter = new(1f, 2f);
        (float cutoffHz, float q) = filter;
        Assert.Equal((1f, 2f), (cutoffHz, q));
        Assert.Equal((1f, 2f), (filter.CutoffHz, filter.Q));
        AssertEquality(filter, new FilterSettings(1f, 2f), [filter with { CutoffHz = 9f }, filter with { Q = 9f }]);

        ReverbSettings reverb = new(1f, 2f, 3f, 4f, 5f);
        (float roomSize, float damping, float wet, float dry, float width) = reverb;
        Assert.Equal((1f, 2f, 3f, 4f, 5f), (roomSize, damping, wet, dry, width));
        Assert.Equal((1f, 2f, 3f, 4f, 5f), (reverb.RoomSize, reverb.Damping, reverb.Wet, reverb.Dry, reverb.Width));
        AssertEquality(
            reverb,
            new ReverbSettings(1f, 2f, 3f, 4f, 5f),
            [
                reverb with { RoomSize = 9f },
                reverb with { Damping = 9f },
                reverb with { Wet = 9f },
                reverb with { Dry = 9f },
                reverb with { Width = 9f },
            ]);

        CompressorSettings compressor = new(1f, 2f, 3f, 4f, 5f);
        (float thresholdDb, float ratio, float attackMs, float releaseMs, float makeupDb) = compressor;
        Assert.Equal((1f, 2f, 3f, 4f, 5f), (thresholdDb, ratio, attackMs, releaseMs, makeupDb));
        Assert.Equal(
            (1f, 2f, 3f, 4f, 5f),
            (compressor.ThresholdDb, compressor.Ratio, compressor.AttackMs, compressor.ReleaseMs, compressor.MakeupDb));
        AssertEquality(
            compressor,
            new CompressorSettings(1f, 2f, 3f, 4f, 5f),
            [
                compressor with { ThresholdDb = 9f },
                compressor with { Ratio = 9f },
                compressor with { AttackMs = 9f },
                compressor with { ReleaseMs = 9f },
                compressor with { MakeupDb = 9f },
            ]);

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

            ReverbSettings reverb = new(value, value, value, value, value);
            Assert.Equal(
                (value, value, value, value, value), (reverb.RoomSize, reverb.Damping, reverb.Wet, reverb.Dry, reverb.Width));

            CompressorSettings compressor = new(value, value, value, value, value);
            Assert.Equal(
                (value, value, value, value, value),
                (compressor.ThresholdDb, compressor.Ratio, compressor.AttackMs, compressor.ReleaseMs, compressor.MakeupDb));

            LimiterSettings limiter = new(value, value);
            Assert.Equal((value, value), (limiter.CeilingDb, limiter.ReleaseMs));
        }
    }

    [Fact]
    public void TryValidate_DoesNotAllocate()
    {
        // Every record with every field valid, and with each field broken in turn: both results, and every field's name.
        List<(Subject Subject, float[] Values)> cases = [];
        foreach (Subject subject in (Subject[])[_filter, _reverb, _compressor, _limiter])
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
        Assert.Equal((4 * Iterations, 14 * Iterations), (valid, invalid));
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

            ReverbSettings reverb = new(i, 1f, 2f, 3f, 4f);
            ReverbSettings otherReverb = reverb with { RoomSize = 5f, Damping = 4f, Wet = 3f, Dry = 2f, Width = 1f };
            (a, b, float c, float d, float e) = otherReverb;
            checksum += (long)(reverb.RoomSize + reverb.Damping + reverb.Wet + reverb.Dry + reverb.Width + a + b + c + d + e);
            checksum += reverb.Equals(otherReverb) ? 1 : 2;
            checksum += reverb == otherReverb || reverb != otherReverb ? reverb.GetHashCode() : 0;

            CompressorSettings compressor = new(i, 1f, 2f, 3f, 4f);
            CompressorSettings otherCompressor =
                compressor with { ThresholdDb = 5f, Ratio = 4f, AttackMs = 3f, ReleaseMs = 2f, MakeupDb = 1f };
            (a, b, c, d, e) = otherCompressor;
            checksum += (long)(compressor.ThresholdDb + compressor.Ratio + compressor.AttackMs + compressor.ReleaseMs);
            checksum += (long)(compressor.MakeupDb + a + b + c + d + e) + (compressor.Equals(otherCompressor) ? 1 : 2);
            checksum += compressor == otherCompressor || compressor != otherCompressor ? compressor.GetHashCode() : 0;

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
        "reverb" => _reverb,
        "compressor" => _compressor,
        "limiter" => _limiter,
        _ => throw new ArgumentOutOfRangeException(nameof(record), record, "No such record."),
    };

    /// <summary>What a check said about a value, with the value so that a failed assertion shows it.</summary>
    private readonly record struct Verdict(float Value, bool Valid, string? Field);

    private sealed record Subject(string[] Fields, float[] Valid, Func<float[], (bool Valid, string? Field)> Validate);
}
