using Brutal.Numerics;
using BrutalEngine.DebugOverlay.Tests.Textures;
using BrutalEngine.Graphics;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Recording;

/// <summary><c>Record</c>'s stats (docs/design/debug-overlay.md section 4, "Draw data", step 4).</summary>
public sealed class RecordStatsTests
{
    [Fact]
    public void Counts_MatchRecording()
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();

        // The first frame makes the atlas and the pipeline; its last command is clipped away, so it isn't a draw call.
        rig.Layout(RecordRig.Windows(2));
        RecordRig.Snapshot drawn = rig.Read()!;
        rig.ChangeCommands((list, i, cmd) =>
        {
            if (list == drawn.Lists.Length - 1 && i == drawn.Lists[list].Commands.Length - 1)
            {
                cmd.ClipRect = new float4(10f, 10f, 10f, 10f);
            }
        });
        Assert.Equal(Expected(drawn, 1, 1, 0, 0, 1), rig.Record(target).Stats);

        // Glyphs at 60 points: a new atlas, and the old one updated a last time.
        rig.Layout(() =>
        {
            TextureRig.Text(60f)();
            RecordRig.Windows(2)();
        });
        Assert.Equal(Expected(rig.Read()!, 0, 1, 1, 0, 0), rig.Record(target).Stats);

        // Then the old atlas is destroyed.
        rig.Layout(RecordRig.Windows(2));
        Assert.Equal(Expected(rig.Read()!, 0, 0, 0, 1, 0), rig.Record(target).Stats);

        // A steady frame creates, updates and destroys nothing.
        rig.Layout(RecordRig.Windows(2));
        OverlayRecordStats steady = rig.Record(target).Stats;
        Assert.Equal(Expected(rig.Read()!, 0, 0, 0, 0, 0), steady);
        Assert.False(steady.CreatedResources);
    }

    [Fact]
    public void Counts_NewFormat_CountsOnePipeline()
    {
        using var rig = new RecordRig();
        OverlayTarget unorm = rig.Target();
        rig.Layout(RecordRig.Windows(1));
        Assert.Equal(1, rig.Record(unorm).Stats.PipelinesCreated);

        rig.Layout(RecordRig.Windows(1));
        OverlayRecordStats srgb = rig.Record(rig.Target(TextureFormat.Bgra8UnormSrgb)).Stats;
        rig.Layout(RecordRig.Windows(1));
        OverlayRecordStats again = rig.Record(unorm).Stats;

        Assert.Equal((1, true), (srgb.PipelinesCreated, srgb.CreatedResources));
        Assert.Equal((0, false), (again.PipelinesCreated, again.CreatedResources));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 0, 0, 0, false)]
    [InlineData(5, 40, 60, 0, 3, 2, 0, false)]
    [InlineData(0, 0, 0, 1, 0, 0, 0, true)]
    [InlineData(0, 0, 0, 0, 0, 0, 1, true)]
    [InlineData(5, 40, 60, 2, 1, 1, 1, true)]
    public void CreatedResources_OnlyWhenTextureOrPipelineCreated(
        int draws, int vertices, int indices, int created, int updated, int destroyed, int pipelines, bool expected)
    {
        var stats = new OverlayRecordStats(draws, vertices, indices, created, updated, destroyed, pipelines);

        Assert.Equal(expected, stats.CreatedResources);
        Assert.False(default(OverlayRecordStats).CreatedResources);
    }

    // The stats of a laid-out frame with the given texture and pipeline counts: its geometry is copied, no draws recorded yet.
    private static OverlayRecordStats Expected(RecordRig.Snapshot drawn, int skipped, int created, int updated, int destroyed, int pipelines)
    {
        _ = skipped;
        return new(0, drawn.TotalVtxCount, drawn.TotalIdxCount, created, updated, destroyed, pipelines);
    }
}
