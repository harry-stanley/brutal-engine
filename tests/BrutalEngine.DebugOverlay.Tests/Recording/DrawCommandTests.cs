using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using BrutalEngine.DebugOverlay.Tests.Textures;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Recording;

/// <summary><c>Record</c>'s per-command draws (docs/design/debug-overlay.md section 4, "Draw data", step 3).</summary>
public sealed class DrawCommandTests
{
    [Fact]
    public void Offsets_AddListStarts()
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout(RecordRig.Windows(3));

        // Offsets inside the lists as ImGui sets them past 65,536 vertices or for a list's later commands.
        rig.ChangeCommands((list, i, cmd) =>
        {
            if (list > 0 && i == 0)
            {
                cmd.VtxOffset = (uint)(3 * list);
                cmd.IdxOffset = (uint)(6 * list);
            }
        });
        RecordRig.Snapshot drawn = rig.Read()!;
        var expected = new List<DrawIndexedArguments>();
        for (int list = 0, firstVertex = 0, firstIndex = 0; list < drawn.Lists.Length; list++)
        {
            RecordRig.DrawList drawList = drawn.Lists[list];
            expected.AddRange(drawList.Commands.Select(c => new DrawIndexedArguments((int)c.ElemCount, 1, (int)c.IdxOffset + firstIndex, (int)c.VtxOffset + firstVertex)));
            (firstVertex, firstIndex) = (firstVertex + drawList.VertexCount, firstIndex + drawList.IndexCount);
        }

        RecordRig.Recorded recorded = rig.Record(target);

        Assert.Equal(expected, recorded.Of<DrawIndexedArguments>(CommandKind.DrawIndexed));
        Assert.Contains(expected, d => d.BaseVertex > 0 && d.FirstIndex > 0);
    }

    [Fact]
    public void BindGroup_SetOnlyWhenTextureChanges()
    {
        using var rig = new RecordRig();
        OverlayTarget target = rig.Target();
        rig.Layout();
        _ = rig.Record(target).Stats;

        // Glyphs at 60 points grow the atlas: this frame's texture step makes texture 2 next to texture 1. The commands
        // then draw with 1, 1, 2, 1, 1, ...: the same texture across lists, a change, and a change back.
        rig.Layout(() =>
        {
            TextureRig.Text(60f)();
            RecordRig.Windows(3)();
        });
        int k = 0;
        rig.ChangeCommands((_, _, cmd) =>
        {
            cmd.TexRef._TexData = default;
            cmd.TexRef._TexID = new ImTextureID(k++ == 2 ? 2 : 1);
        });
        Assert.True(k >= 5, $"{k} commands");

        RecordRig.Recorded recorded = rig.Record(target);

        // Each draw's bind group comes before it, set at the first draw and at each change only.
        string[] expected = [.. Enumerable.Range(0, k).SelectMany(i => i is 0 or 2 or 3 ? new[] { $"group {(i == 2 ? 2 : 1)}", "draw" } : ["draw"])];
        ulong[] groups = [rig.BindGroupId(1), rig.BindGroupId(2)];
        string[] trail = [.. recorded.Commands
            .Where(c => c.Kind is CommandKind.SetBindGroup or CommandKind.DrawIndexed)
            .Select(c => c.Payload is SetBindGroupCommand set ? $"group {(set.Index == 0 ? System.Array.IndexOf(groups, set.BindGroup) + 1 : -1)}" : "draw")];
        Assert.Equal(expected, trail);
    }
}
