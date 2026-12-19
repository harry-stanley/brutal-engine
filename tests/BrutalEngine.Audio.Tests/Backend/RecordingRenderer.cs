using System;
using System.Threading;
using BrutalEngine.Audio.Backend;

namespace BrutalEngine.Audio.Tests.Backend;

/// <summary>
/// Records every <see cref="Render"/> call. It never throws on the audio thread: what a test checks is counted, and
/// <see cref="Rendered"/> is set once <c>signalAfter</c> calls have returned.
/// </summary>
internal sealed class RecordingRenderer(int channels, int signalAfter) : IAudioRenderer, IDisposable
{
    private int _calls;
    private int _partialFrameCalls;
    private int _ownerThreadCalls;
    private int _lastLength = -1;

    /// <summary>The thread that must never call <see cref="Render"/>: the test's.</summary>
    public int OwnerThreadId { get; } = Environment.CurrentManagedThreadId;

    public ManualResetEventSlim Rendered { get; } = new();

    public int Calls => Volatile.Read(ref _calls);

    public int PartialFrameCalls => Volatile.Read(ref _partialFrameCalls);

    public int OwnerThreadCalls => Volatile.Read(ref _ownerThreadCalls);

    public int LastLength => Volatile.Read(ref _lastLength);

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
        if (Interlocked.Increment(ref _calls) == signalAfter)
        {
            Rendered.Set();
        }
    }

    public void Dispose() => Rendered.Dispose();
}
