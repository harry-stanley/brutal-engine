using System;
using System.Threading;
using Xunit;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Holds a loader until the test opens it. Every wait ends with the test's token, or with an assertion after a time that no
/// working run comes near.
/// </summary>
internal sealed class LoadGate : IDisposable
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(60);

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private readonly SemaphoreSlim _held = new(0);
    private readonly ManualResetEventSlim _opened = new();

    /// <summary>Waits until a condition holds, and does something in between.</summary>
    public static void WaitUntil(Func<bool> condition, Action? meanwhile = null)
    {
        long start = Environment.TickCount64;
        while (!condition())
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Assert.True(Environment.TickCount64 - start < _limit.TotalMilliseconds, "The condition didn't come true.");
            meanwhile?.Invoke();
            Thread.Yield();
        }
    }

    /// <summary>For a loader: reports that it is here, and waits until the gate is open.</summary>
    public void Hold()
    {
        _held.Release();
        Assert.True(_opened.Wait(_limit, _token), "The gate wasn't opened.");
    }

    /// <summary>
    /// For the test: waits until this many more loaders are held. Each loader that comes to the gate counts for one call only: a
    /// second wait for the same one ends with the assertion.
    /// </summary>
    public void WaitUntilHeld(int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            Assert.True(_held.Wait(_limit, _token), "No loader came to the gate.");
        }
    }

    public void Open() => _opened.Set();

    /// <summary>Opens the gate from another thread once the calling thread waits.</summary>
    /// <returns>That thread, which has ended when the wait has.</returns>
    public Thread OpenOnceThisThreadWaits()
    {
        Thread waiting = Thread.CurrentThread;
        Thread opener = new(() =>
        {
            // A failed assertion on this thread would end the process, and the gate has to open in any case.
            SpinWait.SpinUntil(() => (waiting.ThreadState & ThreadState.WaitSleepJoin) != 0, _limit);
            Open();
        });
        opener.Start();
        return opener;
    }

    public void Dispose()
    {
        _opened.Set();
        _held.Dispose();
        _opened.Dispose();
    }
}
