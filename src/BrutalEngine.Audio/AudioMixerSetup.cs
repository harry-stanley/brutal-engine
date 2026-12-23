using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Core;

namespace BrutalEngine.Audio;

/// <summary>
/// The bus graph of a mixer as data: every bus with its parent, volume, pan, mute, solo and effects
/// (docs/design/audio.md section 1, "Mixer setup and effects").
/// </summary>
/// <remarks>
/// <para>
/// Five buses exist in every setup: <c>master</c>, which every other bus leads to, and <c>music</c>, <c>sfx</c>,
/// <c>ui</c> and <c>voice</c>. A setup lists a built-in bus to set its values. One it leaves out has the defaults of
/// <see cref="AudioBusSetup"/>, with no effects, so <c>new AudioMixerSetup()</c> stands for the five built-in buses
/// without a limiter. Only <see cref="Default"/> puts one on <c>master</c>.
/// </para>
/// <para>
/// Setting a property checks nothing. A valid setup follows the rules in the property docs here and on
/// <see cref="AudioBusSetup"/>: <see cref="FromJson"/> returns only valid ones, and <see cref="AudioEngine.Create"/> takes
/// only valid ones. <see cref="AudioEngineOptions.Setup"/> says what of a setup the mixer applies so far.
/// </para>
/// <para>
/// An immutable record. <see cref="Buses"/> is kept as given, not copied: equality is the compiler's record equality,
/// which compares that list by reference, not by its buses.
/// </para>
/// <para>
/// Safe to read from any thread while no thread changes the lists it holds. Creating a setup, with
/// <see cref="Default"/>, <see cref="FromJson"/> or a <see langword="with"/> expression too, allocates it; no other
/// public member allocates, except <see cref="ToJson"/> and <c>ToString</c>.
/// </para>
/// </remarks>
public sealed record AudioMixerSetup
{
    /// <summary>The most effects of one bus, and so the number of its slots in the mixer.</summary>
    internal const int MaxEffects = 4;

    /// <summary>The most buses of a setup, the built-in ones included.</summary>
    internal const int MaxBuses = 64;

    private const string Master = "master";

    // The most characters of a name that a message shows, which is all of a valid one.
    private const int MaxShownChars = 64;

    /// <summary>
    /// The setup to start from: the five built-in buses with their defaults, and one effect, a limiter on <c>master</c>
    /// with a ceiling of -1 dBFS and a release of 100 ms. It delays everything alike by 1 ms.
    /// </summary>
    /// <value>A new object each time. Allocates.</value>
    public static AudioMixerSetup Default => new()
    {
        Buses =
        [
            new() { Name = Master, Effects = [AudioEffectSettings.Limiter(new(CeilingDb: -1f, ReleaseMs: 100f))] },
            new() { Name = "music" },
            new() { Name = "sfx" },
            new() { Name = "ui" },
            new() { Name = "voice" },
        ],
    };

    /// <summary>The buses the setup gives values to, in any order.</summary>
    /// <value>
    /// Empty by default. At most 64 buses, counting the built-in ones the list leaves out, so at most 59 besides the
    /// built-in ones; none of them <see langword="null"/>.
    /// </value>
    public IReadOnlyList<AudioBusSetup> Buses { get; init; } = [];

    /// <summary>Reads a mixer setup from its JSON form, a project's <c>*.audiomixer.json</c> file, and checks it.</summary>
    /// <remarks>
    /// <para>
    /// The root is an object with <c>version</c> (1) and <c>buses</c>, a list of objects with the properties of
    /// <see cref="AudioBusSetup"/> under their camelCase names, in any order; one left out has its default, and only a
    /// bus's <c>name</c> must be there. An effect is an object with its <c>kind</c> and every setting of that kind:
    /// <c>none</c>, an empty slot, has none; <c>lowPass</c> and <c>highPass</c> those of <see cref="FilterSettings"/>;
    /// <c>reverb</c>, <c>compressor</c> and <c>limiter</c> those of <see cref="ReverbSettings"/>,
    /// <see cref="CompressorSettings"/> and <see cref="LimiterSettings"/>; and <c>custom</c> has the effect's
    /// <c>name</c>. A number is read as the nearest <see cref="float"/>.
    /// </para>
    /// <para>The failures, in the order they are checked, <see cref="ErrorKind.InvalidData"/> unless stated:</para>
    /// <list type="number">
    /// <item><description>More than 1 MiB, before anything is parsed.</description></item>
    /// <item><description>
    /// Malformed JSON anywhere (a byte order mark, a comment and a trailing comma included), nesting deeper than 32 objects
    /// and arrays, a root that isn't an object or has a property name with an escaped lone surrogate, or a second
    /// <c>version</c>.
    /// </description></item>
    /// <item><description>
    /// <c>version</c> missing, below 1 or not an <see cref="int"/> written as a whole number; a higher one is
    /// <see cref="ErrorKind.Unsupported"/>, whatever else the setup holds.
    /// </description></item>
    /// <item><description>
    /// An unknown property (names are case-sensitive), a repeated one, or a value of the wrong JSON type,
    /// <see langword="null"/> included; a string that isn't valid text is one too.
    /// </description></item>
    /// <item><description>
    /// A <see langword="null"/> in a list, a missing name, kind or setting, an unknown kind, a setting of another kind of
    /// effect or that isn't a number, or a number too large for a <see cref="float"/>.
    /// </description></item>
    /// <item><description>
    /// A rule a valid setup follows, as its message says: <c>mixer setup: bus 1 'cave': Volume is 5, expected 0 to 4</c>.
    /// </description></item>
    /// </list>
    /// <para>
    /// The message of a failure before the last starts with <c>mixer setup JSON: </c>, then names the JSON path where it
    /// has one, then the problem, for example <c>mixer setup JSON: buses[1].effects[0].cutoffHz: expected a number</c>. A
    /// failure of the second or fourth item, but for a root of <see langword="null"/>, also has the position where the
    /// parser stopped, as in <c>(line 3, column 14)</c>. Both count from 1, columns in bytes. A path or a value from the
    /// file is cut to its first 256 characters, with <c>...</c> after them, and everything in it but printable ASCII is
    /// written as <c>\uXXXX</c>.
    /// </para>
    /// <para>
    /// Safe to call from any thread. Never throws because of the input. Reads through source-generated metadata, not
    /// reflection, so it works under NativeAOT. Allocates.
    /// </para>
    /// </remarks>
    /// <param name="utf8">The mixer setup as UTF-8 JSON, without a byte order mark. Not kept.</param>
    /// <returns>
    /// The setup with the buses the file lists, in its order, without adding the built-in ones it leaves out, and with
    /// lists that can't be changed; or an error naming the first failure.
    /// </returns>
    public static Result<AudioMixerSetup> FromJson(ReadOnlySpan<byte> utf8)
    {
        Result<AudioMixerSetup> setup = MixerSetupJson.Read(utf8);
        return setup.IsSuccess && setup.Value.Resolve().TryGetError(out EngineError error) ? error : setup;
    }

    /// <summary>
    /// Writes the setup as JSON, in the form <see cref="FromJson"/> reads and always in the same layout, so saving a setup
    /// that hasn't changed changes no bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The JSON is indented by 2 spaces, with <c>\n</c> line breaks, none after the last bracket, and no byte order mark.
    /// <c>version</c> comes first. The buses keep their order, and the built-in ones the setup leaves out aren't added. A
    /// bus's properties come in the order <c>name</c>, <c>parent</c>, <c>volume</c>, <c>pan</c>, <c>mute</c>, <c>solo</c>,
    /// <c>effects</c>, and an effect's settings after its <c>kind</c> in the order of its settings record. A property at
    /// its default is left out, an empty list too, but an effect always has every setting of its kind. A number is the
    /// shortest that reads back as the same <see cref="float"/>, and <c>-0</c>, which equals 0, is written as <c>0</c>.
    /// </para>
    /// <para>
    /// <see cref="FromJson"/> always reads the result back, as a setup with equal buses that writes the same bytes.
    /// </para>
    /// <para>Safe to call from any thread while no thread changes the setup's lists. Allocates.</para>
    /// </remarks>
    /// <returns>The JSON as UTF-8, in a new array on each call.</returns>
    /// <exception cref="InvalidOperationException">
    /// The setup breaks a rule. The message is the one <see cref="FromJson"/> gives for a file that breaks it, and names
    /// the bus: <c>mixer setup: bus 1 'cave': Volume is 5, expected 0 to 4</c>.
    /// </exception>
    public byte[] ToJson()
    {
        // The list is copied first, so that what is checked is what is written.
        AudioMixerSetup setup = Buses is null ? this : this with { Buses = [.. Buses] };
        Result<ResolvedBus[]> buses = setup.Resolve();
        return buses.TryGetError(out EngineError error)
            ? throw new InvalidOperationException(error.Message)
            : MixerSetupJsonWriter.Write(buses.Value.AsSpan(0, setup.Buses.Count));
    }

    /// <summary>
    /// Checks the setup and returns every bus it stands for: the ones in <see cref="Buses"/> in their order, then the
    /// built-in ones it leaves out, with their defaults, in the order <c>master</c>, <c>music</c>, <c>sfx</c>,
    /// <c>ui</c>, <c>voice</c>.
    /// </summary>
    /// <returns>
    /// <para>
    /// The buses, each with its parent's index and a copy of its effects, so changing the setup's lists afterwards doesn't
    /// change them. Otherwise the first problem, as <see cref="ErrorKind.InvalidData"/> with the message
    /// <c>mixer setup: bus 3 'steps': Volume is 5, expected 0 to 4</c>. It names the bus by its index and name, and an
    /// effect by its index, kind and field; a <see langword="null"/> bus has only its index, and a <see langword="null"/>
    /// list and too many buses are about no bus.
    /// </para>
    /// <para>
    /// The checks, in order: <see cref="Buses"/> isn't <see langword="null"/>. For one bus after another: it isn't
    /// <see langword="null"/>; its name's grammar; no bus before it has that name; <see cref="AudioBusSetup.Volume"/>;
    /// <see cref="AudioBusSetup.Pan"/>; <see cref="AudioBusSetup.Effects"/> isn't <see langword="null"/> and holds at most
    /// 4; the effects, one after another. Then the number of buses, the built-in ones included; every parent, which must
    /// exist, but <c>master</c> must have none: with any parent, one that doesn't exist included, the message says so; and
    /// last, cycles.
    /// </para>
    /// <para>
    /// A cycle's message lists exactly the buses in it, each before the one it feeds, as <c>a -> b -> a</c>. It starts
    /// with the one that comes first in <see cref="Buses"/>, whichever buses lead into the cycle; with several cycles,
    /// that also decides which one is reported.
    /// </para>
    /// <para>
    /// A message doesn't depend on the culture. A name that breaks the grammar can hold anything, so only its first 64
    /// characters are shown, then <c>...</c> if there are more, with everything but printable ASCII written as
    /// <c>\uXXXX</c>.
    /// </para>
    /// </returns>
    /// <remarks>Allocates. Safe to call from any thread while no thread changes the setup's lists.</remarks>
    internal Result<ResolvedBus[]> Resolve()
    {
        if (Buses is null)
        {
            return Invalid("Buses is null");
        }

        List<AudioBusSetup> buses = [];
        Dictionary<string, int> indices = new(StringComparer.Ordinal);
        foreach (AudioBusSetup? given in Buses)
        {
            if (given is null)
            {
                return Invalid($"bus {buses.Count} is null");
            }

            // Copied before the checks, so that what is checked is what is kept.
            AudioBusSetup bus = given.Effects is null ? given : given with { Effects = [.. given.Effects] };
            if (FindProblem(bus, indices) is { } problem)
            {
                return Invalid(buses.Count, bus, problem);
            }

            indices.Add(bus.Name, buses.Count);
            buses.Add(bus);
        }

        foreach (string name in (ReadOnlySpan<string>)[Master, "music", "sfx", "ui", "voice"])
        {
            if (indices.TryAdd(name, buses.Count))
            {
                buses.Add(new() { Name = name });
            }
        }

        return buses.Count > MaxBuses
            ? Invalid($"{buses.Count} buses with the built-in ones, expected at most {MaxBuses}")
            : Connect(buses, indices);
    }

    /// <summary>Finds every bus's parent and refuses cycles.</summary>
    private static Result<ResolvedBus[]> Connect(List<AudioBusSetup> buses, Dictionary<string, int> indices)
    {
        var resolved = new ResolvedBus[buses.Count];
        for (int i = 0; i < resolved.Length; i++)
        {
            AudioBusSetup bus = buses[i];
            int parent = -1;
            if (bus.Name == Master)
            {
                if (bus.Parent is not null)
                {
                    return Invalid(i, bus, "it must have no parent");
                }
            }
            else if (!indices.TryGetValue(bus.Parent ?? Master, out parent))
            {
                return Invalid(i, bus, $"its parent '{Printable(bus.Parent!)}' isn't a bus of the setup");
            }

            resolved[i] = new(bus, parent);
        }

        for (int i = 0; i < resolved.Length; i++)
        {
            // A bus is in a cycle when following the parents from it leads back to it. A walk that gets caught in a cycle
            // the bus isn't part of never does, so it ends after as many steps as there are buses.
            int at = resolved[i].ParentIndex;
            for (int steps = 1; at >= 0 && at != i && steps < resolved.Length; steps++)
            {
                at = resolved[at].ParentIndex;
            }

            if (at == i)
            {
                return Invalid(i, buses[i], $"its parents form a cycle: {DescribeCycle(resolved, i)}");
            }
        }

        return resolved;
    }

    /// <summary>Names a cycle's buses from one of them back to it, each before the one it feeds.</summary>
    private static string DescribeCycle(ResolvedBus[] buses, int start)
    {
        StringBuilder names = new(buses[start].Bus.Name);
        int at = start;
        do
        {
            at = buses[at].ParentIndex;
            _ = names.Append(" -> ").Append(buses[at].Bus.Name);
        }
        while (at != start);
        return names.ToString();
    }

    /// <summary>Checks everything about a bus but its parent, and returns the first problem or null.</summary>
    private static string? FindProblem(AudioBusSetup bus, Dictionary<string, int> indices)
    {
        if (bus.Name is null || !AudioName.IsValid(bus.Name))
        {
            return "the name must be 1 to 64 characters from a-z, 0-9, '.', '_' and '-'";
        }

        if (indices.TryGetValue(bus.Name, out int other))
        {
            return $"the name is already used by bus {other}";
        }

        if (!EffectRange.Contains(bus.Volume, 0f, 4f))
        {
            return string.Create(CultureInfo.InvariantCulture, $"Volume is {bus.Volume}, expected 0 to 4");
        }

        if (!EffectRange.Contains(bus.Pan, -1f, 1f))
        {
            return string.Create(CultureInfo.InvariantCulture, $"Pan is {bus.Pan}, expected -1 to 1");
        }

        if (bus.Effects is null)
        {
            return "Effects is null";
        }

        if (bus.Effects.Count > MaxEffects)
        {
            return $"{bus.Effects.Count} effects, expected at most {MaxEffects}";
        }

        for (int i = 0; i < bus.Effects.Count; i++)
        {
            if (!bus.Effects[i].TryValidate(out string? field))
            {
                return $"effect {i} ({bus.Effects[i].Kind}): {field} isn't valid";
            }
        }

        return null;
    }

    private static EngineError Invalid(int index, AudioBusSetup bus, string problem) =>
        Invalid($"bus {index} {(bus.Name is null ? "(no name)" : $"'{Printable(bus.Name)}'")}: {problem}");

    private static EngineError Invalid(string problem) => new(ErrorKind.InvalidData, "mixer setup: " + problem);

    /// <summary>
    /// Text from a setup or its file as a message shows it: cut to its first characters, then <c>...</c> if there are more,
    /// with everything but printable ASCII written as <c>\uXXXX</c>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="maxChars">The most characters of it to show; an escaped one counts as one.</param>
    /// <returns>The text to show, without quotes around it. Allocates.</returns>
    /// <remarks>Safe to call from any thread.</remarks>
    internal static string Printable(string text, int maxChars = MaxShownChars)
    {
        StringBuilder printable = new();
        foreach (char c in text.AsSpan(0, Math.Min(text.Length, maxChars)))
        {
            _ = c is >= ' ' and <= '~'
                ? printable.Append(c)
                : printable.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
        }

        return text.Length > maxChars ? printable.Append("...").ToString() : printable.ToString();
    }
}
