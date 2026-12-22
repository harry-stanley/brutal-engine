using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Effects;
using CsCheck;

namespace BrutalEngine.Audio.Tests;

/// <summary>Random valid mixer setups, for property tests.</summary>
internal static class MixerSetups
{
    /// <summary>The most user buses a setup may have: 64 with the built-in ones.</summary>
    public const int MaxUserBuses = 59;

    private static readonly string[] _builtIns = ["master", "music", "sfx", "ui", "voice"];

    private static readonly Gen<string> _name =
        Gen.Char["abcdefghijklmnopqrstuvwxyz0123456789._-"].Array[1, 64].Select(chars => new string(chars));

    private static readonly Gen<FilterSettings> _filter =
        Gen.Select(Gen.Float[10f, 20_000f], Gen.Float[0.1f, 10f], (cutoff, q) => new FilterSettings(cutoff, q));

    private static readonly Gen<float> _unit = Gen.OneOf(Gen.Const(0f), Gen.Const(1f), Gen.Float[0f, 1f]);

    private static readonly Gen<AudioEffectSettings> _effect = Gen.OneOf(
        Gen.Const(default(AudioEffectSettings)),
        _filter.Select(AudioEffectSettings.LowPass),
        _filter.Select(AudioEffectSettings.HighPass),
        Gen.Select(_unit, _unit, _unit, _unit, _unit, (room, damping, wet, dry, width) =>
            AudioEffectSettings.Reverb(new(room, damping, wet, dry, width))),
        Gen.Select(
            Gen.Float[-60f, 0f], Gen.Float[1f, 20f], Gen.Float[0.1f, 100f], Gen.Float[10f, 2_000f], Gen.Float[0f, 24f],
            (threshold, ratio, attack, release, makeup) =>
                AudioEffectSettings.Compressor(new(threshold, ratio, attack, release, makeup))),
        Gen.Select(Gen.Float[-12f, 0f], Gen.Float[10f, 1_000f], (ceiling, release) =>
            AudioEffectSettings.Limiter(new(ceiling, release))),
        _name.Select(AudioEffectSettings.Custom));

    private static readonly Gen<BusValues> _values = Gen.Select(
        Gen.OneOf(Gen.Const(0f), Gen.Const(1f), Gen.Const(4f), Gen.Float[0f, 4f]),
        Gen.OneOf(Gen.Const(-1f), Gen.Const(0f), Gen.Const(1f), Gen.Float[-1f, 1f]),
        Gen.Bool,
        Gen.Bool,
        _effect.Array[0, 4],
        Gen.Int[0, 1_000_000],
        Gen.Int,
        (volume, pan, mute, solo, effects, parent, place) => new BusValues(volume, pan, mute, solo, effects, parent, place));

    /// <summary>
    /// A valid setup: up to <see cref="MaxUserBuses"/> user buses (a third of the setups have that many) and any of the
    /// built-in ones, in any order, nested at random, with every setting in its range.
    /// </summary>
    public static Gen<AudioMixerSetup> Valid { get; } = Gen.Select(
        Gen.OneOf(_name.Array[0, 5], _name.Array[0, MaxUserBuses], _name.Array[MaxUserBuses]),
        Gen.Bool.Array[_builtIns.Length],
        _values.Array[MaxUserBuses + _builtIns.Length],
        Make);

    private static AudioMixerSetup Make(string[] userNames, bool[] declared, BusValues[] values)
    {
        string[] missing = [.. _builtIns.Where((_, i) => !declared[i])];

        // The declared buses except master. Each may feed only the ones before it here, so no cycle can arise; sorting
        // mixes the built-in names with the random ones.
        string[] names = [.. userNames.Union(_builtIns).Except(missing).Except(["master"]).Order(StringComparer.Ordinal)];
        List<(int Place, AudioBusSetup Bus)> buses = [];
        for (int i = 0; i < names.Length; i++)
        {
            string?[] parents = [null, "master", .. missing, .. names[..i]];
            buses.Add((values[i].Place, values[i].ToBus(names[i], parents[values[i].Parent % parents.Length])));
        }

        if (declared[0])
        {
            buses.Add((values[^1].Place, values[^1].ToBus("master", parent: null)));
        }

        return new() { Buses = [.. buses.OrderBy(bus => bus.Place).Select(bus => bus.Bus)] };
    }

    /// <summary>The random part of a bus: its settings, which parent it takes and where it stands in the list.</summary>
    private readonly record struct BusValues(
        float Volume, float Pan, bool Mute, bool Solo, AudioEffectSettings[] Effects, int Parent, int Place)
    {
        public AudioBusSetup ToBus(string name, string? parent) =>
            new() { Name = name, Parent = parent, Volume = Volume, Pan = Pan, Mute = Mute, Solo = Solo, Effects = Effects };
    }
}
