using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Recording;

/// <summary><c>Record</c>'s geometry step (docs/design/debug-overlay.md section 4, "Draw data", step 1).</summary>
public sealed class GeometryTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TransientSizes_MatchDrawDataCounts(int oddIndexCount)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(1));
        _ = rig.Record(target).Stats;

        // Counts past the ring, so each allocation gets a dedicated block of exactly its size; the index count is made
        // odd or even, so the rounding up to 4 bytes shows.
        rig.Layout(RecordRig.Windows(1));
        rig.Change(data =>
        {
            data.TotalVtxCount += RecordRig.RingBytes / 20;
            data.TotalIdxCount += (RecordRig.RingBytes / 2) + ((data.TotalIdxCount + oddIndexCount) % 2);
        });
        RecordRig.Snapshot drawn = rig.Read()!;
        Assert.Equal(oddIndexCount, drawn.TotalIdxCount % 2);
        long overflow = rig.Device.Statistics.UploadOverflowBytes;

        RecordRig.Recorded recorded = rig.Record(target);

        SetVertexBufferCommand vertices = Assert.Single(recorded.Of<SetVertexBufferCommand>(CommandKind.SetVertexBuffer));
        SetIndexBufferCommand indices = Assert.Single(recorded.Of<SetIndexBufferCommand>(CommandKind.SetIndexBuffer));
        long vertexBytes = drawn.TotalVtxCount * 20L;
        long indexBytes = ((drawn.TotalIdxCount * 2L) + 3) & ~3L;
        Assert.Equal((0, 0L, vertexBytes), (vertices.Slot, vertices.Offset, rig.BufferSize(vertices.Buffer)));
        Assert.Equal((IndexFormat.Uint16, 0L, indexBytes), (indices.Format, indices.Offset, rig.BufferSize(indices.Buffer)));
        Assert.Equal(overflow + vertexBytes + indexBytes, rig.Device.Statistics.UploadOverflowBytes);
        Assert.Equal((drawn.TotalVtxCount, drawn.TotalIdxCount), (recorded.Stats.Vertices, recorded.Stats.Indices));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void CopiedBytes_MatchDrawLists(int lists)
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(lists));
        RecordRig.Snapshot drawn = rig.Read()!;
        Assert.Equal(lists, drawn.Lists.Length);
        Assert.Equal(lists, drawn.Lists.Select(l => l.Vertices.Length).Distinct().Count());

        // Another renderer's allocation first, so the geometry doesn't start at the ring's offset 0.
        Result<OverlayRecordStats> result = default;
        RecordRig.Recorded recorded = new(default, rig.Frame(list =>
        {
            Assert.True(list.AllocateTransient(3, TransientUsage.Vertex, out _).IsSuccess);
            result = rig.Overlay.Record(list, target);
        }));

        // Both live in the ring, each list's bytes after the one before, in list order.
        Assert.True(result.IsSuccess);
        SetVertexBufferCommand vertices = Assert.Single(recorded.Of<SetVertexBufferCommand>(CommandKind.SetVertexBuffer));
        SetIndexBufferCommand indices = Assert.Single(recorded.Of<SetIndexBufferCommand>(CommandKind.SetIndexBuffer));
        Assert.Equal(drawn.Lists.SelectMany(l => l.Vertices), rig.Bytes(vertices.Buffer, vertices.Offset, drawn.TotalVtxCount * 20));
        Assert.Equal(drawn.Lists.SelectMany(l => l.Indices), rig.Bytes(indices.Buffer, indices.Offset, drawn.TotalIdxCount * 2));
        Assert.True(vertices.Offset > 0);
        Assert.Equal(drawn.Lists.Sum(l => l.VertexCount), drawn.TotalVtxCount);
    }
}
