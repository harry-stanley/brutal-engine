using System;
using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>
/// A source of <paramref name="frames"/> frames whose sample i is i + 1, up to 2^24, where a float still holds it. It notes each
/// call in <paramref name="calls"/>, which several sources can share, or allocates nothing without a list.
/// </summary>
internal sealed class ScriptedSource(string name, List<string>? calls, long frames, int channels = 2, int sampleRate = 48_000)
    : IAudioStreamSource
{
    private long _given;

    /// <summary>What it does in <see cref="Start"/>, and the result.</summary>
    public Func<Result>? OnStart { get; init; }

    /// <summary>What it does before <see cref="Format"/> is read.</summary>
    public Action? OnFormat { get; init; }

    /// <summary>
    /// What it does in <see cref="Read"/>, once it has written its samples. It gets the frames given before, and those of this
    /// call, and returns the result.
    /// </summary>
    public Func<long, int, Result<int>>? OnRead { get; init; }

    /// <summary>What it does in <see cref="Dispose"/>.</summary>
    public Action? OnDispose { get; init; }

    /// <summary>Which samples it gives in place of i + 1.</summary>
    public Func<long, float>? Sample { get; init; }

    /// <summary>How often it was disposed.</summary>
    public int Disposals { get; private set; }

    /// <summary>The threads its members were called on. Has room from the start, so that a call allocates nothing.</summary>
    public HashSet<int> Threads { get; } = new(4);

    public AudioFormat Format
    {
        get
        {
            Note("Format");
            OnFormat?.Invoke();
            return new AudioFormat(sampleRate, channels);
        }
    }

    public Result Start(in AudioStreamStart start)
    {
        Note(calls is null ? "" : string.Create(CultureInfo.InvariantCulture, $"Start {start.StartFrame} {start.Loops} {start.LoopStartFrame}"));
        return OnStart?.Invoke() ?? Result.Success;
    }

    public Result<int> Read(Span<float> destination)
    {
        int asked = destination.Length / channels;
        Note(calls is null ? "" : string.Create(CultureInfo.InvariantCulture, $"Read {asked}"));
        int given = (int)Math.Min(asked, frames - _given);
        for (int i = 0; i < given * channels; i++)
        {
            long sample = (_given * channels) + i;
            destination[i] = Sample is null ? sample + 1 : Sample(sample);
        }

        _given += given;
        return OnRead?.Invoke(_given - given, given) ?? given;
    }

    public void Dispose()
    {
        Disposals++;
        Note("Dispose");
        OnDispose?.Invoke();
    }

    private void Note(string call)
    {
        _ = Threads.Add(Environment.CurrentManagedThreadId);
        calls?.Add($"{name} {call}");
    }
}
