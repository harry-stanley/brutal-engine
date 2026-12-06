using System;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Threading;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests;

/// <summary>
/// A dedicated thread that runs work items one at a time, so a test can create an object there (making that thread its
/// owner), call it from there and dispose it there. Every wait is bounded; an exception in a work item is rethrown on the
/// caller's thread.
/// </summary>
internal sealed class OwnerThread : IDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly BlockingCollection<Action> _work = [];
    private readonly Thread _thread;

    public OwnerThread()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "overlay-test-owner" };
        _thread.Start();
    }

    public T Run<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        using var done = new ManualResetEventSlim();
        _work.Add(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                error = e;
            }
            finally
            {
                done.Set();
            }
        });

        Assert.True(done.Wait(Timeout, TestContext.Current.CancellationToken), "The owner thread didn't finish its work in time.");
        if (error is not null)
        {
            ExceptionDispatchInfo.Throw(error);
        }

        return result;
    }

    public void Run(Action work) => Run<object?>(() =>
    {
        work();
        return null;
    });

    public void Dispose()
    {
        _work.CompleteAdding();
        Assert.True(_thread.Join(Timeout), "The owner thread didn't exit in time.");
        _work.Dispose();
    }

    private void Loop()
    {
        foreach (Action work in _work.GetConsumingEnumerable())
        {
            work();
        }
    }
}
