using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using BrutalEngine.Core.Logging.Sinks;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Allocation;

/// <summary>
/// The overlay never uses BRUTAL's shared <c>ImString</c> arena (docs/design/debug-overlay.md section 3), which nobody
/// in the engine clears. In the timing rows' non-parallel collection, so no other test writes to the arena meanwhile.
/// </summary>
[Collection(nameof(TimingAllocationTests))]
public sealed class ImStringArenaTests
{
    private const int Frames = 200;

    [Fact]
    public void FullTailFrames_NeverUseSharedArena()
    {
        using var fixture = new OverlayFixture();
        var sink = new MemoryLogSink(64, 8 * 1024);
        using Overlay overlay = fixture.Create(fixture.Options() with { LogTail = sink });
        using var frames = new FullFrames(fixture, overlay, sink);

        // A chunk first, so the arena isn't empty and each Begin below adds exactly its one separator byte.
        _ = new ImString("arena probe".AsSpan());
        ReadOnlySpan<byte> start = ImString.SharedStorage.Begin();
        for (int i = 0; i < Frames; i++)
        {
            _ = frames.Run(i);
        }

        ReadOnlySpan<byte> end = ImString.SharedStorage.Begin();

        // Nothing was written between the two Begins but the second one's separator.
        Assert.Equal(1, (long)Unsafe.ByteOffset(ref MemoryMarshal.GetReference(start), ref MemoryMarshal.GetReference(end)));
        Assert.Equal(Frames, frames.FramesDrawn);
    }
}
