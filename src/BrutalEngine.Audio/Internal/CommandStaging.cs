using System;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The owner thread's staging buffer: the commands queued since the last update, and those the command ring had no room
/// for, in the order they were queued (docs/design/audio.md section 4, "Command queue").
/// </summary>
/// <remarks>
/// <para>
/// Owner thread only. A circular buffer in native memory, one 64-byte aligned block from the allocator passed to the
/// constructor and freed by <see cref="Dispose"/>. When it's full, the next command doubles it: a new block replaces the
/// old one, and the buffer never shrinks. The first growth is logged once, at <c>Warning</c>.
/// </para>
/// <para>No member allocates managed memory, except the constructor and a growth.</para>
/// </remarks>
internal sealed unsafe class CommandStaging : IDisposable
{
    private const nuint BlockAlignment = 64;

    private readonly INativeAllocator _allocator;
    private readonly LogCategory _log;
    private AudioCommand* _commands;
    private int _capacity;
    private int _first;
    private int _count;
    private bool _growthLogged;

    /// <summary>Creates an empty buffer.</summary>
    /// <param name="capacity">The number of commands it holds before it grows: a power of two.</param>
    /// <param name="allocator">Where the blocks come from; it must outlive the buffer.</param>
    /// <param name="log">Where the first growth is logged.</param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal CommandStaging(int capacity, INativeAllocator allocator, LogCategory log)
    {
        _allocator = allocator;
        _log = log;
        _capacity = capacity;
        _commands = Allocate(capacity);
    }

    /// <summary>Gets the number of commands the buffer holds before it grows.</summary>
    internal int Capacity => _capacity;

    /// <summary>Gets the number of commands waiting for the ring.</summary>
    internal int Count => _count;

    // Sound: _commands is a live block of exactly _capacity commands. After Dispose both are 0, so the span is empty and
    // an index into it throws.
    private Span<AudioCommand> Slots => new(_commands, _capacity);

    /// <summary>Grows the buffer if it's full, so the next <see cref="Stage"/> can't fail.</summary>
    /// <exception cref="OutOfMemoryException">The allocator failed; nothing changes.</exception>
    internal void EnsureRoom()
    {
        if (_count < _capacity)
        {
            return;
        }

        int capacity = checked(_capacity * 2);
        AudioCommand* grown = Allocate(capacity);

        // Every slot is used, and the oldest command can be in any of them: from it to the end, then from the start.
        // Sound: the new block holds capacity commands, twice what the two copies write.
        Span<AudioCommand> destination = new(grown, capacity);
        Slots[_first..].CopyTo(destination);
        Slots[.._first].CopyTo(destination[(_capacity - _first)..]);

        // Sound: the old block came from this allocator, and nothing refers to it once _commands is replaced.
        _allocator.Free(_commands);
        int previous = _capacity;
        _commands = grown;
        _capacity = capacity;
        _first = 0;
        if (!_growthLogged)
        {
            _growthLogged = true;
            _log.Warning($"The audio commands waiting for the mixer filled the staging buffer, so it grew from {previous} to {capacity}; later growth isn't logged. Either one frame makes more calls than AudioEngineOptions.CommandCapacity, so raise it, or the mixer isn't taking them fast enough.");
        }
    }

    /// <summary>Queues a copy of <paramref name="command"/> after the ones already waiting, growing the buffer if it's full.</summary>
    /// <param name="command">The command.</param>
    /// <exception cref="OutOfMemoryException">The buffer was full and couldn't grow; nothing changes.</exception>
    internal void Stage(in AudioCommand command)
    {
        EnsureRoom();
        Slots[(_first + _count) & (_capacity - 1)] = command;
        _count++;
    }

    /// <summary>
    /// Moves commands to <paramref name="ring"/>, oldest first, until none is left or the ring is full, then publishes
    /// what it moved with one release write. The rest keep waiting, in order.
    /// </summary>
    /// <param name="ring">The command ring; the calling thread is its producer.</param>
    internal void PublishTo(NativeRing<AudioCommand> ring)
    {
        while (_count > 0 && ring.TryWrite(in Slots[_first]))
        {
            _first = (_first + 1) & (_capacity - 1);
            _count--;
        }

        ring.Publish();
    }

    /// <summary>Frees the buffer, and with it the commands still waiting; later calls do nothing.</summary>
    public void Dispose()
    {
        // Sound: the block came from this allocator; Free ignores the null left by an earlier Dispose.
        _allocator.Free(_commands);
        _commands = null;
        _capacity = 0;
        _count = 0;
    }

    // Sound: Allocate returns a block of capacity * 64 bytes, never null, 64-byte aligned (more than a command needs).
    // The slots aren't initialised: only those from _first on, _count of them, are ever read.
    private AudioCommand* Allocate(int capacity) =>
        (AudioCommand*)_allocator.Allocate((nuint)capacity * AudioCommand.SizeInBytes, BlockAlignment);
}
