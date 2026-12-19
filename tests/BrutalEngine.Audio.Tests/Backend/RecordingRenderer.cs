using System;
using System.Threading;
using BrutalEngine.Audio.Backend;

namespace BrutalEngine.Audio.Tests.Backend;

/// <summary>
/// Records every <see cref="Render"/> call. It never throws on the audio thread: what a test checks is counted.
/// <see cref="Rendered"/> is set when call number <c>signalAfter</c> starts. Call number <c>gateCall</c> (0: none)
/// then waits for <see cref="Gate"/> and, when it resumes, records whether <see cref="MarkDisposeReturned"/> had
/// already been called, so a test can see a call still running when the device's <c>Dispose</c> returned.
/// </summary>
internal sealed class RecordingRenderer(int channels, int signalAfter, int gateCall = 0) : IAudioRenderer, IDisposable
{
    private int _calls;
    private int _returns;
    private int _partialFrameCalls;
    private int _ownerThreadCalls;
    private int _lastLength = -1;
    private int _gateTimeouts;
    private int _resumedAfterDisposeReturned = -1;
    private volatile bool _disposeReturned;

    /// <summary>The thread that must never call <see cref="Render"/>: the test's.</summary>
    public int OwnerThreadId { get; } = Environment.CurrentManagedThreadId;

    public ManualResetEventSlim Rendered { get; } = new();

    /// <summary>Holds call number <c>gateCall</c> until set (at most 30 s, then counted in <see cref="GateTimeouts"/>).</summary>
    public ManualResetEventSlim Gate { get; } = new();

    /// <summary>Calls started.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Calls that have returned.</summary>
    public int Returns => Volatile.Read(ref _returns);

    public int PartialFrameCalls => Volatile.Read(ref _partialFrameCalls);

    public int OwnerThreadCalls => Volatile.Read(ref _ownerThreadCalls);

    public int LastLength => Volatile.Read(ref _lastLength);

    public int GateTimeouts => Volatile.Read(ref _gateTimeouts);

    /// <summary>
    /// -1 while the gated call hasn't resumed; then 1 when <see cref="MarkDisposeReturned"/> came before it resumed,
    /// otherwise 0.
    /// </summary>
    public int ResumedAfterDisposeReturned => Volatile.Read(ref _resumedAfterDisposeReturned);

    /// <summary>Called by the test once the device's <c>Dispose</c> has returned.</summary>
    public void MarkDisposeReturned() => _disposeReturned = true;

    public void Render(Span<float> destination)
    {
        if (destination.Length == 0 || destination.Length % channels != 0)
        {
            Interlocked.Increment(ref _partialFrameCalls);
        }

        if (Environment.CurrentManagedThreadId == OwnerThreadId)
        {
            Interlocked.Increment(ref _ownerThreadCalls);
        }

        destination.Clear();
        Volatile.Write(ref _lastLength, destination.Length);
        int call = Interlocked.Increment(ref _calls);
        if (call == signalAfter)
        {
            Rendered.Set();
        }

        if (call == gateCall)
        {
            if (!Gate.Wait(TimeSpan.FromSeconds(30)))
            {
                Interlocked.Increment(ref _gateTimeouts);
            }

            Volatile.Write(ref _resumedAfterDisposeReturned, _disposeReturned ? 1 : 0);
        }

        Interlocked.Increment(ref _returns);
    }

    public void Dispose()
    {
        Rendered.Dispose();
        Gate.Dispose();
    }
}
