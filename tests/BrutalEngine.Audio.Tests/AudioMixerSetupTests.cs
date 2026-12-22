using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Core;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioMixerSetupTests
{
    private const string NameRule = "the name must be 1 to 64 characters from a-z, 0-9, '.', '_' and '-'";

    private static readonly string[] _builtIns = ["master", "music", "sfx", "ui", "voice"];

    private static readonly AudioEffectSettings _limiter = AudioEffectSettings.Limiter(new(CeilingDb: -1f, ReleaseMs: 100f));

    // In range but for the cutoff, which starts at 10 Hz.
    private static readonly AudioEffectSettings _badFilter = AudioEffectSettings.LowPass(new(CutoffHz: 9f, Q: 1f));

    // In range but for the ceiling, which ends at 0 dBFS.
    private static readonly AudioEffectSettings _badLimiter = AudioEffectSettings.Limiter(new(CeilingDb: 1f, ReleaseMs: 100f));

    private static readonly AudioBusSetup _wind = new() { Name = "wind" };

    [Fact]
    public void Bus_Defaults()
    {
        AudioBusSetup bus = new() { Name = "steps" };

        Assert.Equal("steps", bus.Name);
        Assert.Null(bus.Parent);
        Assert.Equal(1f, bus.Volume);
        Assert.Equal(0f, bus.Pan);
        Assert.False(bus.Mute);
        Assert.False(bus.Solo);
        Assert.Empty(bus.Effects);
        Assert.Empty(new AudioMixerSetup().Buses);
    }

    [Fact]
    public void Default_IsANewObjectEachTime()
    {
        AudioMixerSetup setup = AudioMixerSetup.Default;

        Assert.NotSame(setup, AudioMixerSetup.Default);
        Assert.NotSame(setup.Buses[0], AudioMixerSetup.Default.Buses[0]);
        Assert.Equal(_builtIns, setup.Buses.Select(bus => bus.Name));
    }

    // The compiler's equality, which the docs describe: the lists count by reference, not by what they hold.
    [Fact]
    public void Equality_ComparesTheListsByReference()
    {
        AudioEffectSettings[] effects = [_limiter];
        AudioBusSetup bus = _wind with { Effects = effects };
        AudioBusSetup[] buses = [bus];

        Assert.Equal(_wind with { Effects = effects }, bus);
        Assert.NotEqual(_wind with { Effects = [_limiter] }, bus);
        Assert.Equal(new AudioMixerSetup { Buses = buses }, new AudioMixerSetup { Buses = buses });
        Assert.NotEqual(new AudioMixerSetup { Buses = [bus] }, new AudioMixerSetup { Buses = buses });
    }

    // An effect's getters throw for the wrong kind, so printing a setup must not reach them.
    [Fact]
    public void ToString_WithEffects_Prints()
    {
        Assert.StartsWith("AudioBusSetup { Name = master, ", AudioMixerSetup.Default.Buses[0].ToString(), StringComparison.Ordinal);
        Assert.StartsWith("AudioMixerSetup { Buses = ", AudioMixerSetup.Default.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Default_AndEmpty_Resolve()
    {
        ResolvedBus[] defaults = AudioMixerSetup.Default.Resolve().Value;
        ResolvedBus[] empty = new AudioMixerSetup().Resolve().Value;

        foreach (ResolvedBus[] resolved in (ResolvedBus[][])[defaults, empty])
        {
            Assert.Equal(_builtIns, resolved.Select(bus => bus.Bus.Name));
            Assert.Equal([-1, 0, 0, 0, 0], resolved.Select(bus => bus.ParentIndex));
            Assert.All(resolved, bus => Assert.Equal((1f, 0f), (bus.Bus.Volume, bus.Bus.Pan)));
            Assert.All(resolved, bus => Assert.False(bus.Bus.Mute || bus.Bus.Solo));
            Assert.All(resolved[1..], bus => Assert.Empty(bus.Bus.Effects));
        }

        Assert.Equal([_limiter], defaults[0].Bus.Effects);
        Assert.Empty(empty[0].Bus.Effects);
    }

    [Fact]
    public void MissingBuiltIns_AreAdded()
    {
        AudioMixerSetup setup = new()
        {
            Buses =
            [
                new() { Name = "boots", Parent = "steps", Solo = true },
                new() { Name = "sfx", Parent = "world", Volume = 0.5f, Pan = -0.25f, Mute = true, Effects = [default, _limiter] },
                new() { Name = "steps", Parent = "sfx" },
                new() { Name = "world" },
                new() { Name = "menu", Parent = "ui" },
                new() { Name = "radio", Parent = "master" },
            ],
        };

        ResolvedBus[] resolved = setup.Resolve().Value;

        // A null parent and "master" are the same bus, here the first of the four added ones.
        Assert.Equal(
            [
                ("boots", 2), ("sfx", 3), ("steps", 1), ("world", 6), ("menu", 8), ("radio", 6),
                ("master", -1), ("music", 6), ("ui", 6), ("voice", 6),
            ],
            resolved.Select(bus => (bus.Bus.Name, bus.ParentIndex)));
        Assert.True(resolved[0].Bus.Solo);
        AudioBusSetup sfx = resolved[1].Bus;
        Assert.Equal((0.5f, -0.25f, true, false), (sfx.Volume, sfx.Pan, sfx.Mute, sfx.Solo));
        Assert.Equal([default, _limiter], sfx.Effects);
        Assert.Equal(new AudioBusSetup { Name = "voice" }, resolved[9].Bus);
    }

    // Each setup breaks one rule. The culture writes numbers its own way, so the rows don't depend on the host's locale.
    [Theory]
    [InlineData("null list", "Buses is null")]
    [InlineData("null bus", "bus 1 is null")]
    [InlineData("null name", "bus 1 (no name): " + NameRule)]
    [InlineData("empty name", "bus 1 '': " + NameRule)]
    [InlineData("built-in name in upper case", "bus 1 'SFX': " + NameRule)]
    [InlineData("letter outside ASCII", "bus 1 'caf\\u00E9': " + NameRule)]
    [InlineData("digit outside ASCII", "bus 1 'wind\\u0663': " + NameRule)]
    [InlineData("used name", "bus 1 'sfx': the name is already used by bus 0")]
    [InlineData("volume below", "bus 1 'wind': Volume is -0.5, expected 0 to 4")]
    [InlineData("volume above", "bus 1 'wind': Volume is 4.5, expected 0 to 4")]
    [InlineData("volume NaN", "bus 1 'wind': Volume is NaN, expected 0 to 4")]
    [InlineData("pan below", "bus 1 'wind': Pan is -1.5, expected -1 to 1")]
    [InlineData("pan above", "bus 1 'wind': Pan is 1.5, expected -1 to 1")]
    [InlineData("pan NaN", "bus 1 'wind': Pan is NaN, expected -1 to 1")]
    [InlineData("null effects", "bus 1 'wind': Effects is null")]
    [InlineData("effect setting", "bus 1 'wind': effect 2 (LowPass): CutoffHz isn't valid")]
    [InlineData("custom effect name", "bus 1 'wind': effect 0 (Custom): CustomName isn't valid")]
    [InlineData("unknown parent", "bus 1 'wind': its parent 'rain' isn't a bus of the setup")]
    [InlineData("parent in upper case", "bus 1 'wind': its parent 'SFX' isn't a bus of the setup")]
    [InlineData("empty parent", "bus 1 'wind': its parent '' isn't a bus of the setup")]
    [InlineData("master under a bus", "bus 1 'master': it must have no parent")]
    [InlineData("master under itself", "bus 1 'master': it must have no parent")]
    [InlineData("master under no bus", "bus 1 'master': it must have no parent")]
    public void EachRule_NamesTheBus(string rule, string problem)
    {
        AudioBusSetup master = new() { Name = "master" };
        AudioMixerSetup setup = rule switch
        {
            "null list" => new() { Buses = null! },
            "null bus" => Between(null!),
            "null name" => Between(_wind with { Name = null! }),
            "empty name" => Between(_wind with { Name = "" }),
            "built-in name in upper case" => Between(_wind with { Name = "SFX" }),
            "letter outside ASCII" => Between(_wind with { Name = "caf\u00E9" }),
            "digit outside ASCII" => Between(_wind with { Name = "wind\u0663" }),
            "used name" => Between(_wind with { Name = "sfx" }),
            "volume below" => Between(_wind with { Volume = -0.5f }),
            "volume above" => Between(_wind with { Volume = 4.5f }),
            "volume NaN" => Between(_wind with { Volume = float.NaN }),
            "pan below" => Between(_wind with { Pan = -1.5f }),
            "pan above" => Between(_wind with { Pan = 1.5f }),
            "pan NaN" => Between(_wind with { Pan = float.NaN }),
            "null effects" => Between(_wind with { Effects = null! }),
            "effect setting" => Between(_wind with { Effects = [_limiter, default, _badFilter] }),
            "custom effect name" => Between(_wind with { Effects = [AudioEffectSettings.Custom("Echo")] }),
            "unknown parent" => Between(_wind with { Parent = "rain" }),
            "parent in upper case" => Between(_wind with { Parent = "SFX" }),
            "empty parent" => Between(_wind with { Parent = "" }),
            "master under a bus" => Between(master with { Parent = "sfx" }),
            "master under itself" => Between(master with { Parent = "master" }),
            "master under no bus" => Between(master with { Parent = "rain" }),
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "No such rule."),
        };
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NaNSymbol = "none";
        CultureInfo saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            AssertInvalid(setup, problem);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Theory]
    [InlineData("59 user buses", 64, null)]
    [InlineData("60 user buses", 0, "65 buses with the built-in ones, expected at most 64")]
    [InlineData("59 user buses and the built-in ones", 64, null)]
    [InlineData("60 user buses and the built-in ones", 0, "65 buses with the built-in ones, expected at most 64")]
    [InlineData("4 effects", 7, null)]
    [InlineData("5 effects", 0, "bus 1 'wind': 5 effects, expected at most 4")]
    [InlineData("4 empty slots", 7, null)]
    [InlineData("5 empty slots", 0, "bus 1 'wind': 5 effects, expected at most 4")]
    [InlineData("lowest volume and pan", 7, null)]
    [InlineData("highest volume and pan", 7, null)]
    [InlineData("name of 64", 7, null)]
    public void Limits_AreInclusive(string limit, int resolvedBuses, string? problem)
    {
        AudioMixerSetup setup = limit switch
        {
            "59 user buses" => new() { Buses = UserBuses(59) },
            "60 user buses" => new() { Buses = UserBuses(60) },
            "59 user buses and the built-in ones" => new() { Buses = [.. UserBuses(59), .. AudioMixerSetup.Default.Buses] },
            "60 user buses and the built-in ones" => new() { Buses = [.. UserBuses(60), .. AudioMixerSetup.Default.Buses] },
            "4 effects" => Between(_wind with { Effects = [_limiter, _limiter, _limiter, _limiter] }),
            "5 effects" => Between(_wind with { Effects = [_limiter, _limiter, _limiter, _limiter, _limiter] }),
            "4 empty slots" => Between(_wind with { Effects = new AudioEffectSettings[4] }),
            "5 empty slots" => Between(_wind with { Effects = new AudioEffectSettings[5] }),
            "lowest volume and pan" => Between(_wind with { Volume = 0f, Pan = -1f }),
            "highest volume and pan" => Between(_wind with { Volume = 4f, Pan = 1f }),
            "name of 64" => Between(_wind with { Name = new string('w', 64) }),
            _ => throw new ArgumentOutOfRangeException(nameof(limit), limit, "No such limit."),
        };

        if (problem is null)
        {
            Assert.Equal(resolvedBuses, setup.Resolve().Value.Length);
        }
        else
        {
            AssertInvalid(setup, problem);
        }
    }

    // Each word is a bus, with its parent after '>'. The message starts with the cycle's first bus in the list, whichever
    // bus leads into it.
    [Theory]
    [InlineData("a>a", "bus 0 'a': its parents form a cycle: a -> a")]
    [InlineData("a>b b>a", "bus 0 'a': its parents form a cycle: a -> b -> a")]
    [InlineData("a>c b>a c>b", "bus 0 'a': its parents form a cycle: a -> c -> b -> a")]
    [InlineData("x>a a>a", "bus 1 'a': its parents form a cycle: a -> a")]
    [InlineData("x>b a>b b>a", "bus 1 'a': its parents form a cycle: a -> b -> a")]
    [InlineData("x>y y>c z>b a>b b>c c>a", "bus 3 'a': its parents form a cycle: a -> b -> c -> a")]
    [InlineData("x>c c>d d>c a>b b>a", "bus 1 'c': its parents form a cycle: c -> d -> c")]
    [InlineData("ok sfx>music master music>sfx", "bus 1 'sfx': its parents form a cycle: sfx -> music -> sfx")]
    [InlineData("a>master master>a", "bus 1 'master': it must have no parent")]
    public void Cycles_AreNamed(string graph, string problem) => AssertInvalid(Graph(graph), problem);

    // Every bus but master can be in one cycle: 63 of them.
    [Fact]
    public void LongestCycle_IsNamed()
    {
        string[] names = [.. UserBuses(59).Select(bus => bus.Name), .. _builtIns[1..]];
        AudioMixerSetup setup = Graph(string.Join(' ', names.Select((name, i) => $"{name}>{names[(i + 1) % names.Length]}")));

        AssertInvalid(setup, $"bus 0 'user0': its parents form a cycle: {string.Join(" -> ", names)} -> user0");
    }

    // The order: the rules of one bus as in the first rows, for one bus after another; the number of buses; every parent;
    // the cycles.
    [Theory]
    [InlineData("name, volume", "bus 0 'Wind': " + NameRule)]
    [InlineData("used name, volume", "bus 1 'wind': the name is already used by bus 0")]
    [InlineData("volume, pan", "bus 0 'wind': Volume is 5, expected 0 to 4")]
    [InlineData("pan, null effects", "bus 0 'wind': Pan is 2, expected -1 to 1")]
    [InlineData("pan, 5 effects", "bus 0 'wind': Pan is 2, expected -1 to 1")]
    [InlineData("5 effects, bad effect", "bus 0 'wind': 5 effects, expected at most 4")]
    [InlineData("two bad effects", "bus 0 'wind': effect 1 (LowPass): CutoffHz isn't valid")]
    [InlineData("two bad buses", "bus 0 'wind': effect 0 (LowPass): CutoffHz isn't valid")]
    [InlineData("null bus, bad name", "bus 1 is null")]
    [InlineData("parent, a later bus's pan", "bus 1 'rain': Pan is 2, expected -1 to 1")]
    [InlineData("count, the last bus's volume", "bus 60 'wind': Volume is 5, expected 0 to 4")]
    [InlineData("count, parent", "66 buses with the built-in ones, expected at most 64")]
    [InlineData("two bad parents", "bus 0 'wind': its parent 'x' isn't a bus of the setup")]
    [InlineData("parent, master's parent", "bus 0 'wind': its parent 'x' isn't a bus of the setup")]
    [InlineData("cycle, a later bus's parent", "bus 2 'hail': its parent 'x' isn't a bus of the setup")]
    public void TwoFaults_FirstReported(string faults, string problem)
    {
        AudioBusSetup rain = new() { Name = "rain" };
        AudioBusSetup loud = _wind with { Volume = 5f };
        AudioBusSetup orphan = _wind with { Parent = "x" };
        AudioBusSetup[] buses = faults switch
        {
            "name, volume" => [loud with { Name = "Wind" }],
            "used name, volume" => [_wind, loud],
            "volume, pan" => [loud with { Pan = 2f }],
            "pan, null effects" => [_wind with { Pan = 2f, Effects = null! }],
            "pan, 5 effects" => [_wind with { Pan = 2f, Effects = new AudioEffectSettings[5] }],
            "5 effects, bad effect" => [_wind with { Effects = [_badFilter, default, default, default, default] }],
            "two bad effects" => [_wind with { Effects = [default, _badFilter, _badLimiter] }],
            "two bad buses" => [_wind with { Effects = [_badFilter] }, rain with { Volume = 5f }],
            "null bus, bad name" => [_wind, null!, rain with { Name = "Rain" }],
            "parent, a later bus's pan" => [orphan, rain with { Pan = 2f }],
            "count, the last bus's volume" => [.. UserBuses(60), loud],
            "count, parent" => [orphan, .. UserBuses(60)],
            "two bad parents" => [orphan, rain with { Parent = "y" }],
            "parent, master's parent" => [orphan, new() { Name = "master", Parent = "wind" }],
            "cycle, a later bus's parent" =>
                [_wind with { Parent = "rain" }, rain with { Parent = "wind" }, orphan with { Name = "hail" }],
            _ => throw new ArgumentOutOfRangeException(nameof(faults), faults, "No such faults."),
        };

        AssertInvalid(new() { Buses = buses }, problem);
    }

    // A name from a file can hold anything, so it must not break up a log or fill it.
    [Fact]
    public void BadName_IsCutAndEscaped()
    {
        string name = "wind\nERROR forged\u0007\u00E9 ".PadRight(300, 'x');
        string shown = $"wind\\u000AERROR forged\\u0007\\u00E9 {new string('x', 44)}...";

        Assert.Equal(300, name.Length);
        AssertInvalid(Between(_wind with { Name = name }), $"bus 1 '{shown}': {NameRule}");
        AssertInvalid(Between(_wind with { Parent = name }), $"bus 1 'wind': its parent '{shown}' isn't a bus of the setup");

        // 64 characters are shown whole, and one more is cut.
        string longest = new('W', 64);
        AssertInvalid(Between(_wind with { Name = longest }), $"bus 1 '{longest}': {NameRule}");
        AssertInvalid(Between(_wind with { Name = longest + "W" }), $"bus 1 '{longest}...': {NameRule}");
    }

    // Each as the 64th character of a name, the last one shown. The upper-case ones before it make every name invalid.
    [Fact]
    public void BadName_EveryCharacter_IsShownOrEscaped()
    {
        string start = new('W', 63);
        for (int code = 0; code <= char.MaxValue; code++)
        {
            char c = (char)code;
            string shown = char.IsAscii(c) && !char.IsControl(c) ? c.ToString() : $"\\u{code:X4}";

            AssertInvalid(new() { Buses = [new() { Name = start + c }] }, $"bus 0 '{start}{shown}': {NameRule}");
        }
    }

    [Fact]
    public void Resolve_KeepsTheEffectsItChecked()
    {
        ChangingList<AudioEffectSettings> effects = new([_limiter], [_badFilter]);

        ResolvedBus[] resolved = new AudioMixerSetup { Buses = [_wind with { Effects = effects }] }.Resolve().Value;

        Assert.Equal([_limiter], resolved[0].Bus.Effects);
        Assert.Equal([_badFilter], effects);
    }

    [Fact]
    public void Resolve_CopiesTheLists()
    {
        List<AudioEffectSettings> effects = [_limiter];
        List<AudioBusSetup> buses = [_wind with { Effects = effects }];
        AudioMixerSetup setup = new() { Buses = buses };

        ResolvedBus[] resolved = setup.Resolve().Value;
        effects[0] = _badFilter;
        effects.Add(default);
        buses[0] = new() { Name = "rain" };
        buses.Clear();

        Assert.Equal(["wind", .. _builtIns], resolved.Select(bus => bus.Bus.Name));
        Assert.Equal([_limiter], resolved[0].Bus.Effects);

        // The copy can't be changed through a cast either.
        var kept = (IList<AudioEffectSettings>)resolved[0].Bus.Effects;
        _ = Assert.Throws<NotSupportedException>(() => kept[0] = _badFilter);
        Assert.Equal([_limiter], resolved[0].Bus.Effects);
    }

    [Fact]
    public void RandomSetups_ResolveOrNameTheRule()
    {
        int full = 0;
        int nested = 0;
        int later = 0;
        int[] broken = new int[11];
        Gen.Select(MixerSetups.Valid, Gen.Int[0, broken.Length - 1], Gen.Int[0, 63]).Sample(
            (setup, rule, pick) =>
            {
                ResolvedBus[] resolved = setup.Resolve().Value;
                AssertResolves(setup, resolved);
                full += resolved.Length == 64 ? 1 : 0;
                nested += resolved.Any(bus => Depth(resolved, bus) > 3) ? 1 : 0;

                (AudioMixerSetup invalid, string problem) = Break(setup, rule, pick);
                AssertInvalid(invalid, problem);
                broken[rule]++;

                // The search starts at bus 0, so here it met a bus that isn't in the cycle first.
                later += rule == 10 && !problem.StartsWith("bus 0 ", StringComparison.Ordinal) ? 1 : 0;
            },
            iter: 2_000,
            threads: 1);

        Assert.True(full > 200, $"only {full} setups had 64 buses");
        Assert.True(nested > 200, $"only {nested} setups nested more than 3 deep");
        Assert.True(later > 20, $"only {later} cycles left out the first bus");
        Assert.All(broken, count => Assert.True(count > 50, $"a rule was broken only {count} times"));
    }

    /// <summary>Checks a resolved valid setup against the rules, worked out from the setup by name.</summary>
    private static void AssertResolves(AudioMixerSetup setup, ResolvedBus[] resolved)
    {
        string[] declared = [.. setup.Buses.Select(bus => bus.Name)];
        Assert.Equal([.. declared, .. _builtIns.Except(declared)], resolved.Select(bus => bus.Bus.Name));
        for (int i = 0; i < resolved.Length; i++)
        {
            (AudioBusSetup bus, int parent) = resolved[i];
            AudioBusSetup given = i < declared.Length ? setup.Buses[i] : new() { Name = bus.Name };
            Assert.Equal(given with { Effects = bus.Effects }, bus);
            Assert.Equal(given.Effects, bus.Effects);
            Assert.Equal(bus.Name == "master" ? null : given.Parent ?? "master", parent < 0 ? null : resolved[parent].Bus.Name);
        }
    }

    /// <summary>How many buses the sound of a bus passes, itself included, until it has passed master.</summary>
    private static int Depth(ResolvedBus[] resolved, ResolvedBus bus)
    {
        int depth = 1;
        while (bus.ParentIndex >= 0)
        {
            bus = resolved[bus.ParentIndex];
            depth++;
            Assert.True(depth <= 64, "the resolved buses hold a cycle");
        }

        return depth;
    }

    /// <summary>Breaks one rule of a valid setup, at the picked bus, and says what the message must be.</summary>
    private static (AudioMixerSetup Setup, string Problem) Break(AudioMixerSetup setup, int rule, int pick)
    {
        List<AudioBusSetup> buses = setup.Buses.Count > 0 ? [.. setup.Buses] : [new() { Name = "sfx" }];
        int at = pick % buses.Count;
        AudioBusSetup bus = buses[at];
        string where = $"bus {at} '{bus.Name}': ";
        string problem;
        switch (rule)
        {
            case 0:
                buses[at] = null!;
                problem = $"bus {at} is null";
                break;
            case 1:
                buses[at] = bus with { Name = "Bus" };
                problem = $"bus {at} 'Bus': {NameRule}";
                break;
            case 2:
                problem = $"bus {buses.Count} '{bus.Name}': the name is already used by bus {at}";
                buses.Add(bus);
                break;
            case 3:
                buses[at] = bus with { Volume = 4.25f };
                problem = where + "Volume is 4.25, expected 0 to 4";
                break;
            case 4:
                buses[at] = bus with { Pan = -1.25f };
                problem = where + "Pan is -1.25, expected -1 to 1";
                break;
            case 5:
                buses[at] = bus with { Effects = new AudioEffectSettings[5] };
                problem = where + "5 effects, expected at most 4";
                break;
            case 6:
                buses[at] = bus with { Effects = [.. bus.Effects.Take(3), _badFilter] };
                problem = where + $"effect {Math.Min(bus.Effects.Count, 3)} (LowPass): CutoffHz isn't valid";
                break;
            case 7:
                buses.AddRange(UserBuses(60));
                int all = buses.Select(declared => declared.Name).Union(_builtIns).Count();
                problem = $"{all} buses with the built-in ones, expected at most 64";
                break;
            case 8:
                buses[at] = bus with { Parent = "no-such-bus" };
                problem = where
                    + (bus.Name == "master" ? "it must have no parent" : "its parent 'no-such-bus' isn't a bus of the setup");
                break;
            case 9:
                _ = buses.RemoveAll(declared => declared.Name == "master");
                problem = $"bus {buses.Count} 'master': it must have no parent";
                buses.Add(new() { Name = "master", Parent = "voice" });
                break;
            default:
                problem = CloseCycle(buses, bus.Name == "master" ? "voice" : bus.Name);
                break;
        }

        return (new() { Buses = buses }, problem);
    }

    /// <summary>
    /// Follows the parents from a bus up to the one that feeds master, and makes that one feed the first bus instead.
    /// </summary>
    private static string CloseCycle(List<AudioBusSetup> buses, string start)
    {
        List<string> cycle = [];
        for (string? name = start; name is not (null or "master"); name = buses.Find(bus => bus.Name == name)?.Parent)
        {
            cycle.Add(name);
        }

        int last = buses.FindIndex(bus => bus.Name == cycle[^1]);
        if (last < 0)
        {
            last = buses.Count;
            buses.Add(new() { Name = cycle[^1] });
        }

        buses[last] = buses[last] with { Parent = start };

        // The message starts with the cycle's first bus in the list.
        int first = buses.FindIndex(bus => cycle.Contains(bus.Name));
        int turn = cycle.IndexOf(buses[first].Name);
        string names = string.Join(" -> ", cycle.Skip(turn).Concat(cycle.Take(turn + 1)));
        return $"bus {first} '{buses[first].Name}': its parents form a cycle: {names}";
    }

    private static void AssertInvalid(AudioMixerSetup setup, string problem)
    {
        Assert.True(setup.Resolve().TryGetError(out EngineError error), "the setup resolved");
        Assert.Equal(ErrorKind.InvalidData, error.Kind);
        Assert.Equal("mixer setup: " + problem, error.Message);
    }

    /// <summary>A setup with the bus at index 1, between two valid ones, so that a message must name its index.</summary>
    private static AudioMixerSetup Between(AudioBusSetup bus) =>
        new() { Buses = [new() { Name = "sfx" }, bus, new() { Name = "steps" }] };

    private static AudioBusSetup[] UserBuses(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new AudioBusSetup { Name = $"user{i}" })];

    /// <summary>A setup from words like <c>steps</c> and <c>steps>sfx</c>: a bus, and a bus with its parent.</summary>
    private static AudioMixerSetup Graph(string graph)
    {
        IEnumerable<string[]> words = graph.Split(' ').Select(word => word.Split('>'));
        return new() { Buses = [.. words.Select(bus => new AudioBusSetup { Name = bus[0], Parent = bus.ElementAtOrDefault(1) })] };
    }
}
