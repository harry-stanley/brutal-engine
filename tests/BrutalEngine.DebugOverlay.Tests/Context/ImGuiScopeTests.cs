using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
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
    public void EveryNativeCall_HoldsTheProcessWideLock()
    {
        using var fixture = new OverlayFixture();
        Assert.False(ImGuiSerialisation.Lock.IsHeldByCurrentThread);
        Overlay overlay = fixture.Create();
        using (overlay.EnterScope())
        {
            using (overlay.EnterScope())
            {
                ImGuiProbe.RawFrame("Held"u8);
            }
        }

        overlay.Dispose();

        Assert.Equal(fixture.Native.Calls.Count, fixture.Native.LockHeld.Count);
        Assert.Equal(15, fixture.Native.Calls.Count);
        Assert.All(fixture.Native.LockHeld, Assert.True);
    }

    [Fact]
    public void EnterScope_SetOwnContextThrows_LeavesTheLock()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Native.FailSetOwnContext = new InvalidOperationException("injected");
        try
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => overlay.EnterScope().Dispose());

            Assert.Equal("injected", e.Message);
            Assert.False(ImGuiSerialisation.Lock.IsHeldByCurrentThread);
            using (overlay.EnterScope())
            {
                Assert.Equal(overlay.Context, ImGuiProbe.Current);
            }

            Assert.False(ImGuiSerialisation.Lock.IsHeldByCurrentThread);
        }
        finally
        {
            ReleaseLeakedLock();
        }
    }

    [Fact]
    public void ScopeDispose_RestoreThrows_LeavesTheLock()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        try
        {
            ImGuiScope outer = overlay.EnterScope();
            ImGuiScope inner = overlay.EnterScope();

            // The inner scope restores the outer scope's context, the overlay's own, so this fails the inner restore.
            fixture.Native.FailSetOwnContext = new InvalidOperationException("injected");
            InvalidOperationException? thrown = null;
            try
            {
                inner.Dispose();
            }
            catch (InvalidOperationException e)
            {
                thrown = e;
            }

            Assert.Equal("injected", thrown?.Message);
            Assert.True(ImGuiSerialisation.Lock.IsHeldByCurrentThread, "The outer scope's hold was released too.");
            outer.Dispose();
            Assert.False(ImGuiSerialisation.Lock.IsHeldByCurrentThread);
            using (overlay.EnterScope())
            {
                Assert.Equal(overlay.Context, ImGuiProbe.Current);
            }

            Assert.False(ImGuiSerialisation.Lock.IsHeldByCurrentThread);
        }
        finally
        {
            ReleaseLeakedLock();
        }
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
    public void TwoOverlaysOnTwoThreads_FullFrames_KeepOnlyTheirOwnWindows()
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

    /// <summary>
    /// Leaves every hold this thread still has on the lock, so a leak a broken scope caused fails only its own row instead
    /// of blocking every other test's overlays.
    /// </summary>
    private static void ReleaseLeakedLock()
    {
        while (ImGuiSerialisation.Lock.IsHeldByCurrentThread)
        {
            ImGuiSerialisation.Lock.Exit();
        }
    }

    /// <summary>
    /// One overlay's thread: after both overlays exist, 1,000 full frames (<c>BeginFrame</c>, a window of its own name,
    /// <c>Layout</c> with the frame-timings window, <c>Record</c> in a device frame), then a check that its context holds
    /// only its own windows.
    /// </summary>
    private static void Drive(byte[] name, string other, Barrier barrier, ConcurrentQueue<Exception> failures)
    {
        bool arrived = false;
        try
        {
            byte[] windowName = [.. name, 0];
            string own = System.Text.Encoding.UTF8.GetString(name);
            using var fixture = new OverlayFixture();
            using Overlay overlay = fixture.Create();
            Graphics.TextureHandle texture = fixture.Device.CreateTexture(new Graphics.TextureDescription
            {
                Format = Graphics.TextureFormat.Rgba8Unorm,
                Width = 800,
                Height = 600,
                Usage = Graphics.TextureUsage.ColorTarget,
            }).Value;
            var target = new OverlayTarget(fixture.Device.GetDefaultView(texture), 800, 600, Graphics.TextureFormat.Rgba8Unorm);
            OverlayScheduleTimings[] schedules = Panels.LayoutStateTests.Schedules();
            arrived = true;
            Assert.True(barrier.SignalAndWait(OwnerThread.Timeout), "The other overlay's thread didn't arrive in time.");
            int foreignFrames = 0;
            int failedRecords = 0;
            for (int i = 0; i < Frames; i++)
            {
                overlay.BeginFrame(new OverlayInput { Events = default, Delta = OverlayFixture.FrameDelta });
                using (overlay.EnterScope())
                {
                    foreignFrames += ImGuiProbe.Current == overlay.Context ? 0 : 1;
                    _ = ImGui.Begin(windowName.AsSpan(0, name.Length));
                    ImGui.End();
                }

                overlay.Layout(new OverlayStats { FixedSteps = 2, Schedules = schedules });
                _ = fixture.Device.BeginFrame(out Graphics.CommandList commands);
                Result<OverlayRecordStats> recorded = overlay.Record(commands, target);
                failedRecords += recorded.IsSuccess && recorded.Value.DrawCalls > 0 ? 0 : 1;
                _ = fixture.Device.SubmitFrame(commands);
            }

            using (overlay.EnterScope())
            {
                string[] names = [.. ImGuiProbe.WindowNames().Order(StringComparer.Ordinal)];
                Assert.Equal(0, foreignFrames);
                Assert.Equal(0, failedRecords);
                Assert.Equal(Frames, ImGui.GetCurrentContext().FrameCountRendered);
                Assert.Contains(own, names);
                Assert.Contains("Frame timings", names);
                Assert.DoesNotContain(other, names);
                Assert.All(names, n => Assert.True(n == own || n == "Frame timings" || n == "Log" || n == "Debug##Default", $"Unexpected window '{n}'."));
            }

            fixture.Device.Destroy(texture);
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
