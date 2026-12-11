using System;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// The render pass rules (docs/design/graphics-vulkan.md section 10, "Barriers and layouts", its "Render passes" bullet)
/// over the recording seam and made-up tables: the attachment infos as given, the viewport and scissor reset to the full attachment at each begin, the render
/// area over attachments of different sizes and mip levels, and the begin records the backend can't record. The GPU rows
/// are in <see cref="FrameRecorderTests"/>.
/// </summary>
public sealed class PassRecorderTests
{
    private static readonly VkCommandBuffer _commands = new(0x7100);

    // AC3: each begin is followed by the full attachment's viewport (flipped: y = height, height = -height, depth 0 to 1)
    // and scissor, for two passes of different sizes in one stream, the first of which sets its own viewport and scissor.
    [Fact]
    public void Begin_ResetsViewportAndScissor()
    {
        FakeObjects objects = new();
        ulong large = objects.AddView(64, 32).Id;
        ulong small = objects.AddView(16, 8).Id;
        using PlanBuilder plan = new();
        plan.BeginPass([Color(large)])
            .Add(CommandKind.SetViewport, new SetViewportCommand { Viewport = new Viewport(1, 2, 3, 4) })
            .Add(CommandKind.SetScissor, new SetScissorCommand { Scissor = new ScissorRect(1, 2, 3, 4) })
            .EndPass().BeginPass([Color(small)]).EndPass();
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        Assert.Equal(10, native.Calls.Count);
        Assert.IsType<RecordingCommands.Begin>(native.Calls[0]);
        Assert.Equal((0f, 32f, 64f, -32f, 0f, 1f), Values(Assert.IsType<RecordingCommands.Viewport>(native.Calls[1]).Value));
        Assert.Equal((0, 0, 64, 32), Values(Assert.IsType<RecordingCommands.Scissor>(native.Calls[2]).Value));
        Assert.Equal((1f, 6f, 3f, -4f, 0f, 1f), Values(Assert.IsType<RecordingCommands.Viewport>(native.Calls[3]).Value));
        Assert.Equal((1, 2, 3, 4), Values(Assert.IsType<RecordingCommands.Scissor>(native.Calls[4]).Value));
        Assert.IsType<RecordingCommands.End>(native.Calls[5]);
        Assert.IsType<RecordingCommands.Begin>(native.Calls[6]);
        Assert.Equal((0f, 8f, 16f, -8f, 0f, 1f), Values(Assert.IsType<RecordingCommands.Viewport>(native.Calls[7]).Value));
        Assert.Equal((0, 0, 16, 8), Values(Assert.IsType<RecordingCommands.Scissor>(native.Calls[8]).Value));
        Assert.IsType<RecordingCommands.End>(native.Calls[9]);
        Assert.All(native.Calls, call => Assert.Equal(_commands, CommandsOf(call)));
    }

    // Two color attachments and a depth one, each with its own view, ops and clear value: COLOR_ATTACHMENT_OPTIMAL is 2,
    // DEPTH_STENCIL_ATTACHMENT_OPTIMAL 3; LOAD_OP LOAD 0, CLEAR 1, DONT_CARE 2; STORE_OP STORE 0, DONT_CARE 1 (the Vulkan
    // specification's values).
    [Fact]
    public void Begin_Attachments_RecordedAsGiven()
    {
        FakeObjects objects = new();
        (ulong id, VkImageView handle, ulong)[] views = [objects.AddView(32, 32), objects.AddView(32, 32), objects.AddView(32, 32, format: TextureFormat.Depth32Float)];
        AttachmentCommand first = new() { View = views[0].id, Load = LoadOp.Clear, Store = StoreOp.Store, ClearColor = new ColorValue(0.25f, 0.5f, 0.75f, 1f) };
        AttachmentCommand second = new() { View = views[1].id, Load = LoadOp.Load, Store = StoreOp.DontCare, ClearColor = new ColorValue(9, 9, 9, 9) };
        AttachmentCommand depth = new() { View = views[2].id, Load = LoadOp.DontCare, Store = StoreOp.Store, ClearDepth = 0.125f };
        using PlanBuilder plan = new();
        plan.BeginPass([first, second], depth);
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        RecordingCommands.Begin begin = Assert.IsType<RecordingCommands.Begin>(native.Calls[0]);
        Assert.Equal((0, 0, 32, 32, 1, 0, 2, 0), (begin.Info.RenderArea.Offset.X, begin.Info.RenderArea.Offset.Y, begin.Info.RenderArea.Extent.Width, begin.Info.RenderArea.Extent.Height, begin.Info.LayerCount, begin.Info.ViewMask, begin.Info.ColorAttachmentCount, (int)begin.Info.Flags));
        Assert.True(begin.NullStencil);
        Assert.Equal((views[0].handle, 2, 1, 0, 0.25f, 0.5f, 0.75f, 1f), Values(begin.Colors[0]));
        Assert.Equal((views[1].handle, 2, 0, 1, 9f, 9f, 9f, 9f), Values(begin.Colors[1]));
        VkRenderingAttachmentInfo recordedDepth = Assert.NotNull(begin.Depth);
        Assert.Equal((views[2].handle, 3, 2, 0), (recordedDepth.ImageView, (int)recordedDepth.ImageLayout, (int)recordedDepth.LoadOp, (int)recordedDepth.StoreOp));
        Assert.Equal(0.125f, recordedDepth.ClearValue.DepthStencil.Depth);
        Assert.All([.. begin.Colors, recordedDepth], info => Assert.Equal((0, default(VkImageView), 0), ((int)info.ResolveMode, info.ResolveImageView, (int)info.ResolveImageLayout)));
    }

    // Every LoadOp and StoreOp member has VkAttachmentLoadOp's and VkAttachmentStoreOp's value, so recording them as
    // given is the mapping; a literal table from the specification pins it.
    [Theory]
    [InlineData(LoadOp.Load, StoreOp.Store, 0, 0)]
    [InlineData(LoadOp.Clear, StoreOp.DontCare, 1, 1)]
    [InlineData(LoadOp.DontCare, StoreOp.Store, 2, 0)]
    public void Begin_LoadAndStoreOps_HaveVulkanValues(LoadOp load, StoreOp store, int vkLoad, int vkStore)
    {
        Assert.Equal(3, Enum.GetValues<LoadOp>().Length);
        Assert.Equal(2, Enum.GetValues<StoreOp>().Length);
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.BeginPass([new AttachmentCommand { View = objects.AddView(4, 4).Id, Load = load, Store = store }]);
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        VkRenderingAttachmentInfo color = Assert.Single(Assert.IsType<RecordingCommands.Begin>(native.Calls[0]).Colors);
        Assert.Equal((vkLoad, vkStore), ((int)color.LoadOp, (int)color.StoreOp));
    }

    [Fact]
    public void Begin_DepthOnly_HasNoColorAttachments()
    {
        FakeObjects objects = new();
        (ulong id, VkImageView handle, _) = objects.AddView(16, 16, format: TextureFormat.Depth32Float);
        using PlanBuilder plan = new();
        plan.BeginPass([], new AttachmentCommand { View = id, Load = LoadOp.Clear, ClearDepth = 1 });
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        RecordingCommands.Begin begin = Assert.IsType<RecordingCommands.Begin>(native.Calls[0]);
        Assert.Equal(0, begin.Info.ColorAttachmentCount);
        Assert.True(begin.NullColors);
        Assert.Equal(handle, Assert.NotNull(begin.Depth).ImageView);
        Assert.Equal((0, 0, 16, 16), Values(Assert.IsType<RecordingCommands.Scissor>(native.Calls[2]).Value));
    }

    // The area is the smallest width and the smallest height over the attachments, each at its view's base mip level
    // (halved per level, at least 1); the depth attachment counts too. Each row puts the smallest size away from the
    // first attachment.
    [Theory]
    [InlineData(64, 16, 0, 32, 64, 0, 32, 16)]
    [InlineData(128, 128, 0, 128, 128, 2, 32, 32)]
    [InlineData(64, 64, 1, 64, 64, 0, 32, 32)]
    [InlineData(64, 64, 0, 4, 1, 2, 1, 1)]
    public void Begin_RenderArea_IsSmallestSizeAtBaseMip(int width0, int height0, int mip0, int width1, int height1, int mip1, int width, int height)
    {
        foreach (bool secondIsDepth in new[] { false, true })
        {
            FakeObjects objects = new();
            AttachmentCommand first = Color(objects.AddView(width0, height0, mip0).Id);
            AttachmentCommand second = Color(objects.AddView(width1, height1, mip1).Id);
            using PlanBuilder plan = new();
            if (secondIsDepth)
            {
                plan.BeginPass([first], second);
            }
            else
            {
                plan.BeginPass([first, second]);
            }

            RecordingCommands native = new();

            Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

            RecordingCommands.Begin begin = Assert.IsType<RecordingCommands.Begin>(native.Calls[0]);
            Assert.Equal((width, height), (begin.Info.RenderArea.Extent.Width, begin.Info.RenderArea.Extent.Height));
            Assert.Equal((0f, (float)height, (float)width, (float)-height, 0f, 1f), Values(Assert.IsType<RecordingCommands.Viewport>(native.Calls[1]).Value));
            Assert.Equal((0, 0, width, height), Values(Assert.IsType<RecordingCommands.Scissor>(native.Calls[2]).Value));
        }
    }

    // The stack bound is inclusive: eight color attachments and a depth one are all recorded, in order.
    [Fact]
    public void Begin_MostAttachments_AreRecorded()
    {
        FakeObjects objects = new();
        (ulong Id, VkImageView Handle, ulong)[] views = [.. Enumerable.Range(0, PassRecorder.MaxColorAttachments + 1).Select(_ => objects.AddView(8, 8))];
        using PlanBuilder plan = new();
        plan.BeginPass([.. views.Take(PassRecorder.MaxColorAttachments).Select(v => Color(v.Id))], Color(views[^1].Id));
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        RecordingCommands.Begin begin = Assert.IsType<RecordingCommands.Begin>(native.Calls[0]);
        Assert.Equal(8, PassRecorder.MaxColorAttachments);
        Assert.Equal(views.Take(8).Select(v => v.Handle), begin.Colors.Select(c => c.ImageView));
        Assert.Equal(views[^1].Handle, Assert.NotNull(begin.Depth).ImageView);
    }

    // Trailing parts that don't match the payload, a pass with no attachment, and more color attachments than the stack
    // bound are the internal error with no call. The negative count (-1 with depth, no trailing part) is rejected because
    // the pass has no attachment.
    [Theory]
    [InlineData(2, false, 1)]
    [InlineData(1, false, 2)]
    [InlineData(1, true, 1)]
    [InlineData(0, false, 0)]
    [InlineData(9, false, 9)]
    [InlineData(-1, true, 0)]
    public void Begin_MalformedAttachments_IsNativeWithNoCall(int colorCount, bool hasDepth, int trailing)
    {
        FakeObjects objects = new();
        AttachmentCommand[] attachments = [.. Enumerable.Range(0, trailing).Select(_ => Color(objects.AddView(8, 8).Id))];
        using PlanBuilder plan = new();
        plan.Add(CommandKind.BeginRenderPass, new BeginRenderPassCommand { ColorCount = colorCount, HasDepth = hasDepth }, (ReadOnlySpan<AttachmentCommand>)attachments).EndPass();
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, PassRecorder.MalformedPass), (result.Error.Kind, result.Error.Message));
        Assert.Empty(native.Calls);
    }

    // A view id that isn't live, and a live view whose texture isn't live, in the first or a later attachment, are the
    // internal error with no call.
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void Begin_StaleAttachment_IsNativeWithNoCall(int stale, bool textureGone)
    {
        FakeObjects objects = new();
        (ulong Id, VkImageView, ulong Texture)[] views = [objects.AddView(8, 8), objects.AddView(8, 8)];
        if (textureGone)
        {
            Assert.True(objects.Textures.TryRemove(views[stale].Texture, out _));
        }
        else
        {
            Assert.True(objects.Views.TryRemove(views[stale].Id, out _));
        }

        using PlanBuilder plan = new();
        plan.BeginPass([Color(views[0].Id), Color(views[1].Id)]).EndPass();
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, PassRecorder.StaleAttachment), (result.Error.Kind, result.Error.Message));
        Assert.Empty(native.Calls);
    }

    // An attachment's texture comes from the id its view kept, not the view's texture handle: a view whose handle is no
    // longer in the front end's handle table (the transient pool frees it every frame), after one whose handle is,
    // records at its own texture's size, the smaller one here.
    [Fact]
    public void Begin_ViewTextureHandleNotInHandleTable_RecordsFromTheViewsTextureId()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.BeginPass([Color(objects.AddView(8, 8).Id), Color(objects.AddView(4, 6, recordHandle: false).Id)]);
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);

        Assert.True(result.IsSuccess, result.ToString());
        RecordingCommands.Begin begin = Assert.IsType<RecordingCommands.Begin>(native.Calls[0]);
        Assert.Equal((4, 6), (begin.Info.RenderArea.Extent.Width, begin.Info.RenderArea.Extent.Height));
    }

    internal static AttachmentCommand Color(ulong view) => new() { View = view, Load = LoadOp.Clear, Store = StoreOp.Store };

    internal static (float, float, float, float, float, float) Values(VkViewport v) => (v.X, v.Y, v.Width, v.Height, v.MinDepth, v.MaxDepth);

    internal static (int, int, int, int) Values(VkRect2D r) => (r.Offset.X, r.Offset.Y, r.Extent.Width, r.Extent.Height);

    private static (VkImageView, int, int, int, float, float, float, float) Values(VkRenderingAttachmentInfo info)
    {
        Brutal.Numerics.float4 color = info.ClearValue.Color.Float32;
        return (info.ImageView, (int)info.ImageLayout, (int)info.LoadOp, (int)info.StoreOp, color.X, color.Y, color.Z, color.W);
    }

    private static VkCommandBuffer CommandsOf(object call) => call switch
    {
        RecordingCommands.Begin c => c.Commands,
        RecordingCommands.End c => c.Commands,
        RecordingCommands.Viewport c => c.Commands,
        RecordingCommands.Scissor c => c.Commands,
        _ => throw new ArgumentException(call.GetType().Name, nameof(call)),
    };
}
