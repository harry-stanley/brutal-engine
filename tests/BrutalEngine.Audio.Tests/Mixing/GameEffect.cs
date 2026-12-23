using System;
using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Audio.Effects;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// An effect as a game writes it: it doubles the sound and notes every call with its thread. If <paramref name="throwsIn"/>
/// names a method, that one throws once it has done its work, <see cref="Process"/> in the second block.
/// </summary>
internal sealed class GameEffect(string name, List<(string Call, int Thread)> calls, string? throwsIn = null) : IAudioEffect
{
    /// <summary>What it throws; without one, a <see cref="NotSupportedException"/> that names it and the method.</summary>
    public Exception? Failure { get; init; }

    /// <summary>What it does besides in <see cref="Prepare"/>, before that throws.</summary>
    public Action? InPrepare { get; init; }

    /// <summary>What it does besides in <see cref="Dispose"/>, before that throws.</summary>
    public Action? InDispose { get; init; }

    /// <summary>How often it was disposed.</summary>
    public int Disposals { get; private set; }

    /// <summary>The blocks it was given.</summary>
    public int Blocks { get; private set; }

    public void Prepare(AudioFormat format, int maxBlockFrames)
    {
        InPrepare?.Invoke();
        Note(string.Create(CultureInfo.InvariantCulture, $"Prepare {format.SampleRate} {format.Channels} {maxBlockFrames}"), throwsIn == nameof(Prepare));
    }

    public void Process(Span<float> block)
    {
        Blocks++;
        foreach (ref float sample in block)
        {
            sample *= 2f;
        }

        Note(string.Create(CultureInfo.InvariantCulture, $"Process {block.Length}"), throwsIn == nameof(Process) && Blocks == 2);
    }

    public void Reset() => Note("Reset", throwsIn == nameof(Reset));

    public void Dispose()
    {
        Disposals++;
        InDispose?.Invoke();
        Note("Dispose", throwsIn == nameof(Dispose));
    }

    private void Note(string call, bool throws)
    {
        calls.Add(($"{name} {call}", Environment.CurrentManagedThreadId));
        if (throws)
        {
            throw Failure ?? new NotSupportedException($"{name} can't {call}.");
        }
    }
}
