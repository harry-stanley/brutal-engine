using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Audio.Effects;
using Xunit;

namespace BrutalEngine.Audio.Tests.Effects;

public sealed class AudioEffectSettingsTests
{
    private const int Iterations = 1_000;

    private const string Name = "game.bitcrush";

    // Valid values, the ones EffectSettingsTests uses, all different so that a mixed-up field shows.
    private static readonly FilterSettings _filter = new(440f, 2f);
    private static readonly ReverbSettings _reverb = new(0.2f, 0.3f, 0.4f, 0.6f, 0.7f);
    private static readonly CompressorSettings _compressor = new(-24f, 3f, 5f, 250f, 6f);
    private static readonly LimiterSettings _limiter = new(-3f, 50f);

    /// <summary>Every kind with every payload getter that isn't its own.</summary>
    public static TheoryData<AudioEffectKind, string> OtherPayloads
    {
        get
        {
            TheoryData<AudioEffectKind, string> rows = [];
            foreach (AudioEffectKind kind in Enum.GetValues<AudioEffectKind>())
            {
                foreach (string getter in (string[])["Filter", "ReverbParameters", "CompressorParameters", "LimiterParameters", "CustomName"])
                {
                    if (getter != OwnGetter(kind))
                    {
                        rows.Add(kind, getter);
                    }
                }
            }

            return rows;
        }
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass)]
    [InlineData(AudioEffectKind.HighPass)]
    [InlineData(AudioEffectKind.Reverb)]
    [InlineData(AudioEffectKind.Compressor)]
    [InlineData(AudioEffectKind.Limiter)]
    [InlineData(AudioEffectKind.Custom)]
    public void Factories_KeepTheirPayload(AudioEffectKind kind)
    {
        object expected = kind switch
        {
            AudioEffectKind.Reverb => _reverb,
            AudioEffectKind.Compressor => _compressor,
            AudioEffectKind.Limiter => _limiter,
            AudioEffectKind.Custom => Name,
            _ => _filter,
        };

        AudioEffectSettings effect = Valid(kind);

        Assert.Equal(kind, effect.Kind);
        Assert.Equal(expected, Read(effect, OwnGetter(kind)));
    }

    [Fact]
    public void Default_IsNone() => Assert.Equal(AudioEffectKind.None, default(AudioEffectSettings).Kind);

    [Fact]
    public void Custom_NullName_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => AudioEffectSettings.Custom(null!));

        Assert.Equal("name", exception.ParamName);
    }

    [Theory]
    [MemberData(nameof(OtherPayloads))]
    public void OtherPayloads_Throw(AudioEffectKind kind, string getter)
    {
        AudioEffectSettings effect = Valid(kind);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => Read(effect, getter));

        Assert.Equal($"The effect's kind is {kind}, which has no {getter}.", exception.Message);
    }

    // EffectSettingsTests covers every field and edge of the ranges; here one bad field per kind shows that the kind's
    // own payload is the one checked.
    [Theory]
    [InlineData(AudioEffectKind.LowPass, "CutoffHz")]
    [InlineData(AudioEffectKind.HighPass, "Q")]
    [InlineData(AudioEffectKind.Reverb, "Width")]
    [InlineData(AudioEffectKind.Compressor, "MakeupDb")]
    [InlineData(AudioEffectKind.Limiter, "CeilingDb")]
    [InlineData(AudioEffectKind.Custom, "CustomName")]
    [InlineData(AudioEffectKind.None, null)]
    public void TryValidate_NamesTheField(AudioEffectKind kind, string? badField)
    {
        Assert.True(Valid(kind).TryValidate(out string? field));
        Assert.Null(field);

        if (badField is not null)
        {
            Assert.False(Invalid(kind).TryValidate(out field));
            Assert.Equal(badField, field);
        }
    }

    [Theory]
    [InlineData("none and default", true)]
    [InlineData("same filter", true)]
    [InlineData("same reverb", true)]
    [InlineData("same compressor", true)]
    [InlineData("same limiter", true)]
    [InlineData("same name", true)]
    [InlineData("low-pass and high-pass", false)]
    [InlineData("other filter", false)]
    [InlineData("other reverb width", false)]
    [InlineData("other compressor", false)]
    [InlineData("other limiter", false)]
    [InlineData("other name", false)]
    [InlineData("other name casing", false)]
    public void Equality_ComparesTheKindsPayload(string pair, bool equal)
    {
        (AudioEffectSettings left, AudioEffectSettings right) = pair switch
        {
            "none and default" => (new AudioEffectSettings(), default),
            "same filter" => (AudioEffectSettings.LowPass(_filter), AudioEffectSettings.LowPass(_filter)),
            "same reverb" => (AudioEffectSettings.Reverb(_reverb), AudioEffectSettings.Reverb(_reverb)),
            "same compressor" => (AudioEffectSettings.Compressor(_compressor), AudioEffectSettings.Compressor(_compressor)),
            "same limiter" => (AudioEffectSettings.Limiter(_limiter), AudioEffectSettings.Limiter(_limiter)),

            // Another string with the same characters.
            "same name" => (AudioEffectSettings.Custom(Name), AudioEffectSettings.Custom(new string(Name.AsSpan()))),
            "low-pass and high-pass" => (AudioEffectSettings.LowPass(_filter), AudioEffectSettings.HighPass(_filter)),
            "other filter" => (AudioEffectSettings.LowPass(_filter), AudioEffectSettings.LowPass(_filter with { Q = 9f })),
            "other reverb width" => (AudioEffectSettings.Reverb(_reverb), AudioEffectSettings.Reverb(_reverb with { Width = 0f })),
            "other compressor" =>
                (AudioEffectSettings.Compressor(_compressor), AudioEffectSettings.Compressor(_compressor with { Ratio = 9f })),
            "other limiter" => (AudioEffectSettings.Limiter(_limiter), AudioEffectSettings.Limiter(_limiter with { ReleaseMs = 90f })),
            "other name" => (AudioEffectSettings.Custom("echo1"), AudioEffectSettings.Custom("echo2")),
            "other name casing" => (AudioEffectSettings.Custom("echo"), AudioEffectSettings.Custom("Echo")),
            _ => throw new ArgumentOutOfRangeException(nameof(pair), pair, "No such pair."),
        };

        Assert.Equal(equal, left.Equals(right));
        Assert.Equal(equal, left == right);
        Assert.Equal(!equal, left != right);
        if (equal)
        {
            Assert.Equal(left.GetHashCode(), right.GetHashCode());
        }
    }

    // The payload getters of the other kinds throw, so printing must not read them.
    [Fact]
    public void ToString_PrintsOnlyTheKindsPayload()
    {
        Assert.Equal("AudioEffectSettings { Kind = None }", default(AudioEffectSettings).ToString());
        Assert.Equal($"AudioEffectSettings {{ Kind = LowPass, Filter = {_filter} }}", Valid(AudioEffectKind.LowPass).ToString());
        Assert.Equal($"AudioEffectSettings {{ Kind = HighPass, Filter = {_filter} }}", Valid(AudioEffectKind.HighPass).ToString());
        Assert.Equal(
            $"AudioEffectSettings {{ Kind = Reverb, ReverbParameters = {_reverb} }}", Valid(AudioEffectKind.Reverb).ToString());
        Assert.Equal(
            $"AudioEffectSettings {{ Kind = Compressor, CompressorParameters = {_compressor} }}",
            Valid(AudioEffectKind.Compressor).ToString());
        Assert.Equal(
            $"AudioEffectSettings {{ Kind = Limiter, LimiterParameters = {_limiter} }}", Valid(AudioEffectKind.Limiter).ToString());
        Assert.Equal("AudioEffectSettings { Kind = Custom, CustomName = game.bitcrush }", Valid(AudioEffectKind.Custom).ToString());
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Warm up the exact calls first, so first-use runtime work (the default equality comparers) isn't counted.
        _ = Exercise(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        (long checksum, int valid, int invalid) = Exercise(Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);

        // Every kind has a valid value, and every kind but None an invalid one.
        Assert.Equal((7 * Iterations, 6 * Iterations), (valid, invalid));
    }

    /// <summary>
    /// Calls every member of the union except <c>ToString</c> and <c>Equals(object)</c> on every kind, folding each
    /// result into a checksum so none is dropped, and counts what the checks said.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (long Checksum, int Valid, int Invalid) Exercise(int iterations)
    {
        long checksum = 0;
        int valid = 0;
        int invalid = 0;
        for (int i = 0; i < iterations; i++)
        {
            checksum += (long)Valid(AudioEffectKind.LowPass).Filter.CutoffHz + (long)Valid(AudioEffectKind.HighPass).Filter.Q;
            checksum += (long)(Valid(AudioEffectKind.Reverb).ReverbParameters.Width * 10f);
            checksum += (long)Valid(AudioEffectKind.Compressor).CompressorParameters.Ratio;
            checksum += (long)Valid(AudioEffectKind.Limiter).LimiterParameters.ReleaseMs;
            checksum += Valid(AudioEffectKind.Custom).CustomName.Length;

            for (int kind = 0; kind <= (int)AudioEffectKind.Custom; kind++)
            {
                AudioEffectSettings effect = Valid((AudioEffectKind)kind);
                AudioEffectSettings other = Invalid((AudioEffectKind)kind);
                checksum += (int)effect.Kind + (effect.Equals(other) ? 1 : 2);
                checksum += effect == other || effect != other ? effect.GetHashCode() : 0;
                valid += effect.TryValidate(out _) ? 1 : 0;
                invalid += other.TryValidate(out string? field) ? 0 : field.Length > 0 ? 1 : 0;
            }
        }

        return (checksum, valid, invalid);
    }

    /// <summary>An effect of a kind whose settings are all in range; None is the default.</summary>
    private static AudioEffectSettings Valid(AudioEffectKind kind) => kind switch
    {
        AudioEffectKind.LowPass => AudioEffectSettings.LowPass(_filter),
        AudioEffectKind.HighPass => AudioEffectSettings.HighPass(_filter),
        AudioEffectKind.Reverb => AudioEffectSettings.Reverb(_reverb),
        AudioEffectKind.Compressor => AudioEffectSettings.Compressor(_compressor),
        AudioEffectKind.Limiter => AudioEffectSettings.Limiter(_limiter),
        AudioEffectKind.Custom => AudioEffectSettings.Custom(Name),
        _ => default,
    };

    /// <summary>An effect of a kind with one bad field, which the factories take unchecked; None has none.</summary>
    private static AudioEffectSettings Invalid(AudioEffectKind kind) => kind switch
    {
        AudioEffectKind.LowPass => AudioEffectSettings.LowPass(_filter with { CutoffHz = 9f }),
        AudioEffectKind.HighPass => AudioEffectSettings.HighPass(_filter with { Q = 11f }),
        AudioEffectKind.Reverb => AudioEffectSettings.Reverb(_reverb with { Width = float.NaN }),
        AudioEffectKind.Compressor => AudioEffectSettings.Compressor(_compressor with { MakeupDb = 25f }),
        AudioEffectKind.Limiter => AudioEffectSettings.Limiter(_limiter with { CeilingDb = 1f }),
        AudioEffectKind.Custom => AudioEffectSettings.Custom("Bitcrush"),
        _ => default,
    };

    private static string? OwnGetter(AudioEffectKind kind) => kind switch
    {
        AudioEffectKind.LowPass or AudioEffectKind.HighPass => "Filter",
        AudioEffectKind.Reverb => "ReverbParameters",
        AudioEffectKind.Compressor => "CompressorParameters",
        AudioEffectKind.Limiter => "LimiterParameters",
        AudioEffectKind.Custom => "CustomName",
        _ => null,
    };

    private static object Read(AudioEffectSettings effect, string? getter) => getter switch
    {
        "Filter" => effect.Filter,
        "ReverbParameters" => effect.ReverbParameters,
        "CompressorParameters" => effect.CompressorParameters,
        "LimiterParameters" => effect.LimiterParameters,
        "CustomName" => effect.CustomName,
        _ => throw new ArgumentOutOfRangeException(nameof(getter), getter, "No such getter."),
    };
}
