using System.Runtime.InteropServices;

namespace BrutalEngine.Audio.Tests.Threading;

/// <summary>
/// A test-local entry the size of the mixer's command (64 bytes): a sequence number and seven words derived from it,
/// so a torn or stale slot read shows as a word that doesn't match its sequence.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct CommandPayload
{
    private readonly long _w1;
    private readonly long _w2;
    private readonly long _w3;
    private readonly long _w4;
    private readonly long _w5;
    private readonly long _w6;
    private readonly long _w7;

    private CommandPayload(long sequence)
    {
        Sequence = sequence;
        _w1 = Word(sequence, 1);
        _w2 = Word(sequence, 2);
        _w3 = Word(sequence, 3);
        _w4 = Word(sequence, 4);
        _w5 = Word(sequence, 5);
        _w6 = Word(sequence, 6);
        _w7 = Word(sequence, 7);
    }

    public long Sequence { get; }

    public static CommandPayload For(long sequence) => new(sequence);

    /// <summary>Returns whether every word matches <paramref name="sequence"/>.</summary>
    public bool Matches(long sequence) =>
        Sequence == sequence && _w1 == Word(sequence, 1) && _w2 == Word(sequence, 2) && _w3 == Word(sequence, 3)
        && _w4 == Word(sequence, 4) && _w5 == Word(sequence, 5) && _w6 == Word(sequence, 6) && _w7 == Word(sequence, 7);

    private static long Word(long sequence, int index) => (sequence * 0x5DEE_CE66_DL) ^ ((long)index << 56);
}

/// <summary>
/// A test-local entry the size of the audio-event slot (24 bytes): a sequence number and two words derived from it.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct EventPayload
{
    private readonly long _w1;
    private readonly long _w2;

    private EventPayload(long sequence)
    {
        Sequence = sequence;
        _w1 = ~sequence;
        _w2 = sequence * 31;
    }

    public long Sequence { get; }

    public static EventPayload For(long sequence) => new(sequence);

    /// <summary>Returns whether every word matches <paramref name="sequence"/>.</summary>
    public bool Matches(long sequence) => Sequence == sequence && _w1 == ~sequence && _w2 == sequence * 31;
}

/// <summary>
/// A test-local entry for the managed ring: a sequence number and a reference, as the worker's stream events carry an
/// <c>EngineError</c>.
/// </summary>
internal readonly record struct ManagedPayload(long Sequence, object? Detail);
