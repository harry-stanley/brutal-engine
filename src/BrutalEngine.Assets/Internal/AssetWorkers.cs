using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;

namespace BrutalEngine.Assets.Internal;

/// <summary>
/// The worker threads of an asset database, the loads that wait for one of them, and the loads that have come back.
/// </summary>
/// <remarks>
/// <para>
/// Only the database's owner thread calls the members. A load that it hands over (<see cref="Post"/>) comes back once:
/// through <see cref="TryTakeArrived"/>, <see cref="TakeBack"/> or <see cref="TryDrop"/>. In between, the owner leaves it
/// alone. The lock that a load goes through both ways is what makes its fields visible to the other thread.
/// </para>
/// <para>Without anything to do, the threads sleep. They are background threads, so they never keep a process alive.</para>
/// </remarks>
internal sealed class AssetWorkers
{
    // Guards everything below, and the Stage of each load. The workers wait on it for a load, and the owner for a result.
    private readonly object _gate = new();

    // Also has the entries of loads that the owner took back, and older entries of the ones it raised, until they are the first
    // when somebody looks for a load.
    private readonly PriorityQueue<LinkedListNode<AssetLoad?>, (int Priority, long Number, long Place)> _queue = new();
    private readonly LinkedList<AssetLoad?> _arrived = new();
    private readonly List<Thread> _threads = [];

    // The load that the owner waits for.
    private AssetLoad? _awaited;
    private volatile int _arrivedCount;

    // How many workers sleep, since the last time they were all woken.
    private int _idleCount;
    private bool _stops;

    // The bound, and the sum of what the loads count that a worker has started and that aren't done with.
    private readonly long _maxInFlightBytes;
    private long _inFlightBytes;

    /// <summary>Starts the threads, named "BrutalEngine.Assets.Worker 0" and so on.</summary>
    /// <param name="count">How many, from 1 (not checked).</param>
    /// <param name="maxInFlightBytes">
    /// <see cref="AssetDatabaseOptions.MaxInFlightBytes"/>, from 1 (not checked).
    /// </param>
    /// <param name="start">Starts one thread. When it throws, the threads before that one have ended.</param>
    internal AssetWorkers(int count, long maxInFlightBytes, Action<Thread> start)
    {
        _maxInFlightBytes = maxInFlightBytes;

        // Now, so that no thread that has started can fail to get into the list: Stop waits only for those in it.
        _threads.EnsureCapacity(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                Thread thread = new(Work)
                {
                    IsBackground = true,
                    Name = string.Create(CultureInfo.InvariantCulture, $"BrutalEngine.Assets.Worker {i}"),
                };
                start(thread);
                _threads.Add(thread);
            }
        }
        catch
        {
            Stop();
            throw;
        }
    }

    /// <summary>How many results have arrived and weren't taken yet. Takes no lock.</summary>
    internal int ArrivedCount => _arrivedCount;

    /// <summary>How many bytes the loads count that a worker has started, until <see cref="GiveBytesBack"/>.</summary>
    internal long InFlightBytes
    {
        get
        {
            lock (_gate)
            {
                return _inFlightBytes;
            }
        }
    }

    /// <summary>
    /// How many workers have looked for a load since the last change that could have brought one, and sleep because there was
    /// none that they can start. Once every worker is idle or has a load, nothing starts until the owner thread changes
    /// something. Tests wait for that.
    /// </summary>
    internal int IdleCount
    {
        get
        {
            lock (_gate)
            {
                return _idleCount;
            }
        }
    }

    /// <summary>Called by a worker that has started a load, before its first step. Tests hold the worker there.</summary>
    internal Action? BeforeLoad { get; set; }

    /// <summary>Hands a load over. When this throws, it hasn't.</summary>
    /// <param name="load">A load of which no step has run.</param>
    /// <param name="turn">Its turn: the lowest one runs first.</param>
    internal void Post(AssetLoad load, (int Priority, long Number, long Place) turn)
    {
        // Now, so that handing it back takes no memory.
        load.Arrival = new LinkedListNode<AssetLoad?>(load);
        lock (_gate)
        {
            _queue.Enqueue(load.Arrival, turn);
            load.Stage = AssetLoadStage.Queued;
            WakeIfOneCanStart();
        }
    }

    /// <summary>Makes room for calls of <see cref="Raise"/>, which then don't throw.</summary>
    /// <param name="count">How many.</param>
    internal void ReserveRaises(int count)
    {
        lock (_gate)
        {
            _queue.EnsureCapacity(_queue.Count + count);
        }
    }

    /// <summary>Gives a load a better turn. Does nothing when a worker has started it.</summary>
    /// <param name="load">A load that was handed over and hasn't come back.</param>
    /// <param name="turn">Its new turn, which is lower than the one it has.</param>
    internal void Raise(AssetLoad load, (int Priority, long Number, long Place) turn)
    {
        lock (_gate)
        {
            if (load.Stage == AssetLoadStage.Queued)
            {
                _queue.Enqueue(load.Arrival!, turn);
                WakeIfOneCanStart();
            }
        }
    }

    /// <summary>Takes the result that arrived first.</summary>
    /// <param name="load">The load, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="false"/> when none has arrived.</returns>
    internal bool TryTakeArrived([NotNullWhen(true)] out AssetLoad? load)
    {
        lock (_gate)
        {
            load = _arrived.First?.Value;
            if (load is not null)
            {
                TakeArrived(load);
            }

            return load is not null;
        }
    }

    /// <summary>
    /// Takes one load back: at once when no worker has started it or its result has arrived, and otherwise when it arrives.
    /// </summary>
    /// <param name="load">A load that was handed over and hasn't come back.</param>
    /// <returns><see langword="true"/> when no step of it has run.</returns>
    internal bool TakeBack(AssetLoad load)
    {
        lock (_gate)
        {
            _awaited = load;
            while (load.Stage == AssetLoadStage.Started)
            {
                Monitor.Wait(_gate);
            }

            _awaited = null;
            if (load.Stage == AssetLoadStage.Queued)
            {
                ComeBack(load);
                WakeIfOneCanStart();
                return true;
            }

            TakeArrived(load);
            return false;
        }
    }

    /// <summary>Takes a load back if no worker has started it. It never runs then.</summary>
    /// <param name="load">A load that was handed over and hasn't come back.</param>
    /// <returns><see langword="false"/> when a worker has started it, so its result arrives or has arrived.</returns>
    internal bool TryDrop(AssetLoad load)
    {
        lock (_gate)
        {
            if (load.Stage != AssetLoadStage.Queued)
            {
                return false;
            }

            ComeBack(load);
            WakeIfOneCanStart();
            return true;
        }
    }

    /// <summary>
    /// Stops counting the bytes of a load that has come back, once its result is done with. Does nothing for one that no
    /// worker had started.
    /// </summary>
    /// <param name="load">A load that has come back.</param>
    internal void GiveBytesBack(AssetLoad load)
    {
        lock (_gate)
        {
            _inFlightBytes -= load.InFlightBytes;
            load.InFlightBytes = 0;
            WakeIfOneCanStart();
        }
    }

    /// <summary>
    /// Keeps the threads from starting another load, without waiting for them. The loads they have still come back.
    /// </summary>
    internal void StopStarting()
    {
        lock (_gate)
        {
            _stops = true;
            WakeAll();
        }
    }

    /// <summary>
    /// Ends the threads, each after the load it has, and waits for that. The loads that weren't started never run. What has
    /// arrived can still be taken.
    /// </summary>
    internal void Stop()
    {
        StopStarting();
        _threads.ForEach(thread => thread.Join());
        _queue.Clear();
    }

    private void TakeArrived(AssetLoad load)
    {
        _arrived.Remove(load.Arrival!);
        _arrivedCount--;
        ComeBack(load);
    }

    private static void ComeBack(AssetLoad load)
    {
        load.Stage = AssetLoadStage.Owned;
        load.Arrival!.Value = null;
    }

    // Whether a worker can start a load now: the first one in the queue, if it fits. What the queue still has of loads that were
    // taken back, or started through a newer entry, goes first, because it must not keep others waiting. With nothing counted
    // any load fits: one that is larger than the bound would never run otherwise.
    private bool CanStart([NotNullWhen(true)] out AssetLoad? load)
    {
        while (_queue.TryPeek(out LinkedListNode<AssetLoad?>? entry, out _))
        {
            load = entry.Value;
            if (load?.Stage == AssetLoadStage.Queued)
            {
                // Not as a sum, which the largest bound could make overflow.
                return _inFlightBytes == 0 || load.Size <= _maxInFlightBytes - _inFlightBytes;
            }

            _queue.Dequeue();
        }

        load = null;
        return false;
    }

    private void WakeIfOneCanStart()
    {
        if (CanStart(out _))
        {
            WakeAll();
        }
    }

    private void WakeAll()
    {
        _idleCount = 0;
        Monitor.PulseAll(_gate);
    }

    private void Work()
    {
        bool goesOn = true;
        while (goesOn)
        {
            goesOn = RunNext();
        }
    }

    // Waits for a load and runs it. False when the thread has to end. It has a frame of its own, because the last load, and
    // with it an object that may be unloaded by now, would otherwise stay reachable from this thread while it sleeps.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool RunNext()
    {
        if (!TryStart(out AssetLoad? load))
        {
            return false;
        }

        BeforeLoad?.Invoke();

        // Never throws, so nothing ends this thread but Stop.
        load.RunOnWorker();
        lock (_gate)
        {
            // Only now is it known how much an import gives.
            long imported = load.Imported?.Data.Length ?? 0;
            load.InFlightBytes += imported;
            _inFlightBytes += imported;
            _arrived.AddLast(load.Arrival!);
            _arrivedCount++;
            load.Stage = AssetLoadStage.Arrived;
            if (_awaited == load)
            {
                // All, because workers wait here too.
                WakeAll();
            }
        }

        return true;
    }

    // Waits for the next load. False when the thread has to end.
    private bool TryStart([NotNullWhen(true)] out AssetLoad? load)
    {
        lock (_gate)
        {
            while (!_stops)
            {
                if (CanStart(out load))
                {
                    _queue.Dequeue();
                    load.Stage = AssetLoadStage.Started;
                    load.InFlightBytes = load.Size;
                    _inFlightBytes += load.Size;
                    return true;
                }

                // A worker sleeps only while the first load in the queue doesn't fit, or there is none. Only the owner changes
                // that, and each of its calls that can looks whether a load can start then: Post and Raise bring one to the
                // front, TryDrop and TakeBack take the one there away, and GiveBytesBack makes room. The last three can let
                // several start, so all workers are woken, and each looks for itself. StopStarting wakes all of them whatever
                // is queued. The owner can sleep here too, in TakeBack, but never while it makes these calls. What it waits for
                // is a result, which never needs room: the load has started.
                _idleCount++;
                Monitor.Wait(_gate);
            }

            load = null;
            return false;
        }
    }
}
