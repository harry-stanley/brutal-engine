using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using Brutal.ImGuiApi;
using BrutalEngine.DebugOverlay.Internal;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Context;

public sealed unsafe class ImGuiScopeTests
{
    private const int Frames = 1000;

    [Fact]
    public void EveryOverlayCall_RestoresPreviousContext()
    {
        using var fixture = new OverlayFixture();
        using var sentinel = new SentinelContext();

        Overlay overlay = fixture.Create();
        Assert.Equal(sentinel.Context, ImGuiProbe.Current);

        using (overlay.EnterScope())
        {
            Assert.Equal(overlay.Context, ImGuiProbe.Current);
        }

        Assert.Equal(sentinel.Context, ImGuiProbe.Current);
        overlay.Dispose();
        Assert.Equal(sentinel.Context, ImGuiProbe.Current);
    }

    [Fact]
    public void Scope_HoldsTheProcessWideLockUntilDisposed()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        Assert.False(ImGuiSerialisation.Lock.IsHeldByCurrentThread);

        using (overlay.EnterScope())
        {
            using (overlay.EnterScope())
            {
                Assert.True(ImGuiSerialisation.Lock.IsHeldByCurrentThread);
            }

            Assert.True(ImGuiSerialisation.Lock.IsHeldByCurrentThread);
        }

        Assert.False(ImGuiSerialisation.Lock.IsHeldByCurrentThread);
    }

    [Fact]
    public void Scope_ReenteredOnSameThread_DoesNotDeadlock()
    {
        using var fixture = new OverlayFixture();
        using var sentinel = new SentinelContext();
        using Overlay overlay = fixture.Create();
        using Overlay second = Overlay.Create(fixture.Options()).Value;

        using (overlay.EnterScope())
        {
            using (overlay.EnterScope())
            {
                Assert.Equal(overlay.Context, ImGuiProbe.Current);
            }

            Assert.Equal(overlay.Context, ImGuiProbe.Current);
            using (second.EnterScope())
            {
                Assert.Equal(second.Context, ImGuiProbe.Current);
            }

            Assert.Equal(overlay.Context, ImGuiProbe.Current);
        }

        Assert.Equal(sentinel.Context, ImGuiProbe.Current);
    }

    [Fact]
    public void Dispose_WhileOwnContextCurrent_LeavesNoContextCurrent()
    {
        using var fixture = new OverlayFixture();
        using var sentinel = new SentinelContext();
        Overlay overlay = fixture.Create();
        ImGui.SetCurrentContext((ImGuiContext*)overlay.Context);

        overlay.Dispose();

        nint after = ImGuiProbe.Current;

        // Before asserting: the sentinel's clean-up would crash in ImGui with a destroyed context current.
        ImGui.SetCurrentContext((ImGuiContext*)sentinel.Context);
        Assert.Equal(0, after);
    }

    [Fact]
    public void TwoOverlaysOnTwoThreads_KeepOnlyTheirOwnWindows()
    {
        var failures = new ConcurrentQueue<Exception>();
        using var barrier = new Barrier(2);
        var first = new Thread(() => Drive("First"u8.ToArray(), "Second", barrier, failures));
        var second = new Thread(() => Drive("Second"u8.ToArray(), "First", barrier, failures));

        first.Start();
        second.Start();

        Assert.True(first.Join(OwnerThread.Timeout), "The first overlay's thread didn't finish in time.");
        Assert.True(second.Join(OwnerThread.Timeout), "The second overlay's thread didn't finish in time.");
        Assert.Empty(failures);
    }

    private static void Drive(byte[] name, string other, Barrier barrier, ConcurrentQueue<Exception> failures)
    {
        bool arrived = false;
        try
        {
            byte[] windowName = [.. name, 0];
            string own = System.Text.Encoding.UTF8.GetString(name);
            using var fixture = new OverlayFixture();
            using Overlay overlay = fixture.Create();
            arrived = true;
            Assert.True(barrier.SignalAndWait(OwnerThread.Timeout), "The other overlay's thread didn't arrive in time.");
            int foreignFrames = 0;
            for (int i = 0; i < Frames; i++)
            {
                using (overlay.EnterScope())
                {
                    foreignFrames += ImGuiProbe.Current == overlay.Context ? 0 : 1;
                    ImGuiProbe.RawFrame(windowName.AsSpan(0, name.Length));
                }
            }

            using (overlay.EnterScope())
            {
                string[] names = [.. ImGuiProbe.WindowNames().Order(StringComparer.Ordinal)];
                Assert.Equal(0, foreignFrames);
                Assert.Contains(own, names);
                Assert.DoesNotContain(other, names);
                Assert.All(names, n => Assert.True(n == own || n == "Debug##Default", $"Unexpected window '{n}'."));
            }
        }
        catch (Exception e)
        {
            failures.Enqueue(e);
            if (!arrived)
            {
                // Releases the other thread instead of leaving it waiting for this one until its timeout.
                barrier.RemoveParticipant();
            }
        }
    }
}
