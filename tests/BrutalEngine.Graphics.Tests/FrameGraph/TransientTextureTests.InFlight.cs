using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Graphics.Tests.Device;
using Xunit;
using Op = BrutalEngine.TestUtilities.FakeBackendOperation;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>A pooled texture is handed out again only once the frame that last used it has completed.</summary>
public sealed partial class TransientTextureTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Reuse_WaitsForTheFrameThatLastUsedIt(int framesInFlight)
    {
        using var fixture = new DeviceFixture();
        GraphicsDevice device = fixture.Create(fixture.Options() with { FramesInFlight = framesInFlight });
        var ids = new List<ulong>();

        for (int frame = 0; frame < 3 * framesInFlight; frame++)
        {
            _ = device.BeginFrame(out CommandList commands);
            ids.Add(fixture.BackendDevice.Objects.GetId(commands.CreateTransientTexture(_light).Value));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        }

        // The first frames in flight each get their own texture; frame f then gets frame f - framesInFlight's, whose
        // slot BeginFrame waited for.
        Assert.Equal(framesInFlight, ids.Distinct().Count());
        Assert.Equal(framesInFlight, fixture.BackendDevice.Calls.Count(call => call.Operation == Op.CreateTexture));
        for (int frame = framesInFlight; frame < ids.Count; frame++)
        {
            Assert.Equal(ids[frame - framesInFlight], ids[frame]);
        }
    }
}
