using System;
using System.Threading;
using BrutalEngine.Audio.Backend;
using Xunit;

namespace BrutalEngine.Audio.Sdl3.Tests;

/// <summary>
/// A renderer that notes how it is called and then runs a test's code, on SDL's audio thread. It writes silence unless that
/// code writes something else.
/// </summary>
internal sealed class TestRenderer(Action<Span<float>>? render = null) : IAudioRenderer
{
    private readonly int[] _frames = new int[8];
    private int _calls;
    private int _threadId;
    private int _wrongLengths;

    /// <summary>The calls so far, the one that runs included.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>The managed id of the thread that made the last call.</summary>
    public int ThreadId => Volatile.Read(ref _threadId);

    /// <summary>The calls whose length wasn't 1 to 32 whole blocks of 256 stereo frames.</summary>
    public int WrongLengths => Volatile.Read(ref _wrongLengths);

    /// <summary>The frames asked for in the first calls, at most 8 of them.</summary>
    public string FirstFrames(int calls) => string.Join(' ', _frames[..calls]);

    public void Render(Span<float> destination)
    {
        if (_calls < _frames.Length)
        {
            _frames[_calls] = destination.Length / 2;
        }

        if (destination.Length % 512 != 0 || destination.Length is < 512 or > 32 * 512)
        {
            _wrongLengths++;
        }

        Volatile.Write(ref _threadId, Environment.CurrentManagedThreadId);
        Volatile.Write(ref _calls, _calls + 1);
        destination.Clear();
        render?.Invoke(destination);
    }

    /// <summary>Waits until <see cref="Calls"/> is at least <paramref name="calls"/>.</summary>
    public void WaitForCalls(int calls) => WaitUntil(() => Calls >= calls, $"{calls} calls");

    /// <summary>Waits for a condition: until the test is cancelled, or 30 s at the most.</summary>
    public static void WaitUntil(Func<bool> condition, string what)
    {
        long deadline = Environment.TickCount64 + 30_000;
        while (!condition())
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Assert.True(Environment.TickCount64 < deadline, $"Waited 30 s for {what}.");
            _ = Thread.Yield();
        }
    }
}
