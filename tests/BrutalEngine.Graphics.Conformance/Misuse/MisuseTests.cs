using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Conformance.FrameGraph;
using BrutalEngine.Graphics.Conformance.Lifetimes;
using BrutalEngine.Graphics.Conformance.Swapchain;
using BrutalEngine.Graphics.Recording;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Misuse;

/// <summary>
/// The Misuse category (docs/design/graphics.md section 15: "every exception documented in this note"): one row per
/// documented misuse exception that no other conformance row already asserts, each asserting the exception's exact type
/// and the part of its message that tells it apart. <see cref="MisuseChecklist"/> maps every documented exception to
/// its row, here or in another category.
/// </summary>
/// <remarks>
/// Three theories by what a row needs: <see cref="Documented_Throws"/> runs on the fixture's device through a
/// <see cref="MisuseKit"/>; <see cref="Window_Throws"/> on a <see cref="PresentingWindow"/>; <see cref="Lost_Throws"/> on
/// a <see cref="LostDevice"/>, whose device logs its loss lines to its own log. Every row runs the misuse as its
/// last call, after its own set-up, and undoes what it opened (a frame, a debug group) in a <c>finally</c> where the
/// throw leaves it open. The class runs in <see cref="SwapchainGroup"/>, because two theories open SDL windows.
/// </remarks>
[Collection(SwapchainGroup.Name)]
[Trait("Category", "Gpu")]
public sealed class MisuseTests(ITestOutputHelper output)
{
    private const int LossCode = -4;

    internal static readonly Dictionary<string, (Action<MisuseKit> Act, Type Exception, string Message)> Rows = new()
    {
        // Section 1, object model.
        ["device used after Dispose"] = (k => Disposed(k), typeof(ObjectDisposedException), "Object name: 'BrutalEngine.Graphics.GraphicsDevice'"),

        // Section 2, device creation.
        ["options FramesInFlight 4"] = (k => Create(k, k.Fixture.Options with { FramesInFlight = 4 }), typeof(ArgumentOutOfRangeException), "GraphicsDeviceOptions.FramesInFlight must be from 1 to 3."),
        ["options null logger"] = (k => Create(k, k.Fixture.Options with { Logger = null! }), typeof(ArgumentException), "GraphicsDeviceOptions.Logger must not be null."),
        ["options features overlap"] = (k => Create(k, k.Fixture.Options with { RequiredFeatures = GraphicsFeatures.TimestampQueries, OptionalFeatures = GraphicsFeatures.TimestampQueries }), typeof(ArgumentException), "GraphicsDeviceOptions.RequiredFeatures and OptionalFeatures must not overlap; both have TimestampQueries."),

        // Section 4, frames.
        ["BeginFrame with a frame open"] = (k => { _ = k.Commands; _ = k.Device.BeginFrame(out _); }, typeof(InvalidOperationException), "BeginFrame: frame 0 is already open; submit it first."),
        ["SubmitFrame with a stale command list"] = (k => { CommandList old = k.Commands; k.Submit(); _ = k.Commands; _ = k.Device.SubmitFrame(old); }, typeof(InvalidOperationException), "SubmitFrame: the command list isn't the open frame's (open frame: 1). Use the one the last BeginFrame returned, once."),
        ["SubmitFrame with a foreign command list"] = (k => ForeignSubmit(k), typeof(InvalidOperationException), "SubmitFrame: the command list isn't the open frame's (open frame: 0). Use the one the last BeginFrame returned, once."),
        ["command list used after its frame"] = (k => { CommandList old = k.Commands; k.Submit(); _ = k.Commands; _ = old.BeginComputePass(); }, typeof(InvalidOperationException), "CommandList.BeginComputePass: the caller belongs to frame 0, which isn't the open frame (open frame: 1). Use the command list the last BeginFrame returned, and its encoders."),

        // Section 5, resources.
        ["Destroy of a default view"] = (k => k.Device.Destroy(k.Device.GetDefaultView(k.Frames.Target)), typeof(InvalidOperationException), "Destroy: TextureView(0:1) 'sample target' is its texture's default view, which is destroyed with the texture."),

        // Section 6, uploads, transient data and readback.
        ["Destroy of an alias"] = (k => { _ = k.Commands.AllocateTransient(64, TransientUsage.Vertex, out TransientAllocation a); k.Device.Destroy(a.Buffer); }, typeof(ArgumentException), "Destroy: the buffer is a transient allocation's, which the device owns; it goes stale when its frame is submitted."),
        ["alias used after its frame"] = (k => { _ = k.Commands.AllocateTransient(64, TransientUsage.Vertex, out TransientAllocation a); k.Submit(); k.Pass.SetVertexBuffer(0, a.Buffer); }, typeof(StaleHandleException), "is stale: it has been freed"),
        ["copy with a null handle"] = (k => k.Commands.CopyBufferToBuffer(new BufferCopy { Source = default, Destination = k.Frames.Readback(), Size = 4 }), typeof(ArgumentException), "The Buffer handle is null."),
        ["copy with a stale handle"] = (k => StaleCopy(k), typeof(StaleHandleException), "is stale: it has been freed"),
        ["TryReadBuffer of a non-Readback buffer"] = (k => k.Device.TryReadBuffer(k.Frames.IdentityTint, 0, new byte[4]), typeof(ArgumentException), "GraphicsDevice.TryReadBuffer: buffer 'identity tint' has GpuOnly memory; only Readback buffers can be read."),
        ["TryReadBuffer empty"] = (k => k.Device.TryReadBuffer(k.Frames.Readback(), 0, []), typeof(ArgumentOutOfRangeException), "GraphicsDevice.TryReadBuffer: destination.Length must be from 1 to the 16384 bytes from offset 0 to the end of buffer 'readback', but is 0."),
        ["TryReadBuffer outside the buffer"] = (k => k.Device.TryReadBuffer(k.Frames.Readback(), FrameKit.ImageBytes - 2, new byte[4]), typeof(ArgumentOutOfRangeException), "GraphicsDevice.TryReadBuffer: destination.Length must be from 1 to the 2 bytes from offset 16382 to the end of buffer 'readback', but is 4."),
        ["copy rule: usage"] = (k => k.Commands.CopyBufferToBuffer(new BufferCopy { Source = k.Frames.IdentityTint, Destination = k.Frames.Readback(), Size = 4 }), typeof(ArgumentException), "BufferCopy.Source must be a buffer with CopySource usage, but has Uniform, CopyDestination (debug name 'identity tint')."),
        ["copy rule: buffer range"] = (k => k.Commands.CopyBufferToBuffer(new BufferCopy { Source = k.Frames.Buffer(256, BufferUsage.CopySource, "source"), Destination = k.Frames.Readback(), Size = 512 }), typeof(ArgumentOutOfRangeException), "BufferCopy.Size must be at most the source buffer's size minus SourceOffset (256), but is 512 (debug name 'source')."),
        ["copy rule: texture location"] = (k => k.Commands.CopyTextureToBuffer(TargetCopy(k) with { Texture = new TextureLocation(k.Frames.Target, MipLevel: 1) }), typeof(ArgumentOutOfRangeException), "TextureBufferCopy.Texture.MipLevel must be from 0 to the texture's mip levels minus 1 (0), but is 1 (debug name 'sample target')."),
        ["copy rule: aspect"] = (k => k.Commands.CopyTextureToBuffer(TargetCopy(k) with { Texture = new TextureLocation(k.Frames.Target, Aspect: TextureAspect.Depth) }), typeof(ArgumentException), "TextureBufferCopy.Texture.Aspect must be Color for the texture's Rgba8Unorm format, but is Depth (debug name 'sample target')."),
        ["copy rule: row pitch"] = (k => k.Commands.CopyTextureToBuffer(TargetCopy(k) with { BytesPerRow = FrameKit.Pitch + 4 }), typeof(ArgumentException), "TextureBufferCopy.BytesPerRow must be a multiple of 256, but is 260 (debug name 'readback')."),
        ["copy rule: WriteTexture data"] = (k => k.Device.WriteTexture(new TextureWrite { Target = new TextureLocation(k.Frames.Texture(TextureUsage.CopyDestination, "written")), Region = new TextureRegion(0, 0, FrameKit.Extent, FrameKit.Extent) }, new byte[16]), typeof(ArgumentOutOfRangeException), "TextureWrite.data.Length must be at least BytesPerRow * (Region.Height - 1) + Region.Width * texel size (16384), but is 16 (debug name 'written')."),
        ["copy rule: texture copy format"] = (k => TextureCopyAcrossFormats(k), typeof(ArgumentException), "TextureCopy.Destination must have the source's format (Rgba8Unorm), but has Rgba16Float (debug name 'half float')."),

        // Section 7, shaders and pipelines.
        ["SPIR-V length"] = (k => k.Device.CreateShaderModule(new ShaderModuleDescription { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, new byte[6]) }, DebugName = "short" }), typeof(ArgumentException), "ShaderModuleDescription.Code[0].Bytes must be a whole number of 4-byte SPIR-V words, but is 6 bytes long (debug name 'short')."),
        ["SPIR-V magic"] = (k => k.Device.CreateShaderModule(new ShaderModuleDescription { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, new byte[8]) }, DebugName = "no magic" }), typeof(ArgumentException), "ShaderModuleDescription.Code[0].Bytes must start with the SPIR-V magic number 0x07230203 (little-endian), but starts with 0x00000000 (debug name 'no magic')."),
        ["pipeline formats differ from the attachments"] = (k => HalfFloatPass(k).SetPipeline(k.Frames.SamplePipeline(TextureFormat.Rgba8Unorm)), typeof(InvalidOperationException), "RenderPassEncoder.SetPipeline: pipeline 'sample pipeline' targets color [Rgba8Unorm], depth Undefined, 1 sample(s), but the pass's attachments are color [Rgba16Float], depth Undefined, 1 sample(s)."),

        // Section 8, bind groups.
        ["bind group entry of the wrong type"] = (k => Group(k, (k, view) => [BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, k.Frames.Sampler), BindGroupEntry.FromSampler(2, k.Frames.Sampler)]), typeof(ArgumentException), "BindGroupDescription.Entries[2] is a Sampler entry, but binding 2 is a UniformBuffer"),
        ["bind group binding missing"] = (k => Group(k, (k, view) => [BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, k.Frames.Sampler)]), typeof(ArgumentException), "BindGroupDescription.Entries leave binding 2 element 0 (UniformBuffer) empty"),
        ["bind group binding filled twice"] = (k => Group(k, (k, view) => [BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, k.Frames.Sampler), BindGroupEntry.FromBuffer(2, new BufferBinding(k.Frames.IdentityTint)), BindGroupEntry.FromBuffer(2, new BufferBinding(k.Frames.IdentityTint))]), typeof(ArgumentException), "must not repeat a binding and array element, but binding 2 element 0 is also Entries[2]'s"),
        ["bind group buffer without the needed usage"] = (k => Group(k, (k, view) => [BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, k.Frames.Sampler), BindGroupEntry.FromBuffer(2, new BufferBinding(k.Frames.Buffer(256, BufferUsage.CopyDestination, "not uniform")))]), typeof(ArgumentException), "BindGroupDescription.Entries[2] binds a buffer without Uniform usage"),
        ["layout with a duplicate binding"] = (k => k.Device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.Sampler), new(0, ShaderStages.Fragment, BindingType.Sampler) }, DebugName = "duplicate" }), typeof(ArgumentException), "BindGroupLayoutDescription.Entries[1].Binding must be unique, but 0 is also Entries[0]'s (debug name 'duplicate')."),
        ["layout entry count 0"] = (k => k.Device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.Sampler, Count: 0) }, DebugName = "empty entry" }), typeof(ArgumentOutOfRangeException), "BindGroupLayoutDescription.Entries[0].Count must be at least 1, but is 0 (debug name 'empty entry')."),

        // Section 9, encoding rules.
        ["pass begun with a pass open"] = (k => { _ = k.Pass; _ = k.Commands.BeginComputePass(); }, typeof(InvalidOperationException), "CommandList.BeginComputePass: pass 0 is open; call End on its encoder first."),
        ["copy with a pass open"] = (k => { _ = k.Pass; k.Frames.CopyTarget(k.Commands, k.Frames.Readback()); }, typeof(InvalidOperationException), "CommandList.CopyTextureToBuffer: pass 0 is open; call End on its encoder first."),
        ["SubmitFrame with a pass open"] = (k => { _ = k.Pass; _ = k.Device.SubmitFrame(k.Commands); }, typeof(InvalidOperationException), "GraphicsDevice.SubmitFrame: pass 0 is open; call End on its encoder first."),
        ["draw without a pipeline"] = (k => k.EmptyPass.Draw(new DrawArguments(3)), typeof(InvalidOperationException), "RenderPassEncoder.Draw: no pipeline is set in the pass; call SetPipeline first."),
        ["draw without a declared bind group"] = (k => k.Pass.Draw(new DrawArguments(6)), typeof(InvalidOperationException), "RenderPassEncoder.Draw: no bind group is set at index 0, which the pipeline layout declares; call SetBindGroup after SetPipeline."),
        ["draw without a declared vertex buffer"] = (k => NoVertexBuffer(k), typeof(InvalidOperationException), "RenderPassEncoder.Draw: no vertex buffer is set at slot 0, which the pipeline declares; call SetVertexBuffer first."),
        ["push constants past the range"] = (k => k.Compute.PushConstants(default(Matrix4x4), 64), typeof(InvalidOperationException), "ComputePassEncoder.PushConstants: 64 byte(s) at offset 64 don't lie inside the pipeline layout's 88-byte push-constant range."),
        ["attachment sampled in its pass"] = (k => SampledAttachment(k), typeof(InvalidOperationException), "RenderPassEncoder.SetBindGroup: bind group 'samples the attachment' binds texture 'drawn and sampled', an attachment of the pass; a texture can't be both in one pass."),
        ["debug group open at a pass's End"] = (k => { k.Pass.PushDebugGroup(k.Label); try { k.Pass.End(); } finally { k.Pass.PopDebugGroup(); } }, typeof(InvalidOperationException), "RenderPassEncoder.End: 1 debug group(s) pushed in the pass aren't popped; call PopDebugGroup first."),
        ["debug group open at SubmitFrame"] = (k => { k.Commands.PushDebugGroup(k.Label); try { _ = k.Device.SubmitFrame(k.Commands); } finally { k.Commands.PopDebugGroup(); } }, typeof(InvalidOperationException), "GraphicsDevice.SubmitFrame: 1 debug group(s) pushed in the frame aren't popped; call PopDebugGroup first."),
        ["SetBindGroup before SetPipeline"] = (k => { BindGroupHandle group = k.SampleGroup(); k.EmptyPass.SetBindGroup(0, group); }, typeof(InvalidOperationException), "RenderPassEncoder.SetBindGroup: no pipeline is set in the pass; call SetPipeline first."),
        ["DrawIndexed without an index buffer"] = (k => { BindGroupHandle group = k.SampleGroup(); k.Pass.SetBindGroup(0, group); k.Pass.DrawIndexed(new DrawIndexedArguments(6)); }, typeof(InvalidOperationException), "RenderPassEncoder.DrawIndexed: no index buffer is set in the pass; call SetIndexBuffer first."),
        ["debug group without a label"] = (k => k.Pass.PushDebugGroup(default), typeof(ArgumentException), "RenderPassEncoder.PushDebugGroup: a debug group needs a label; default(DebugLabel) names nothing."),
        ["frame debug group closed in a pass"] = (k => FrameGroupClosedInPass(k), typeof(InvalidOperationException), "RenderPassEncoder.PopDebugGroup: no debug group pushed in the pass is open."),

        // Section 9, checks that aren't encoding rules.
        ["null pipeline"] = (k => k.EmptyPass.SetPipeline(default), typeof(ArgumentException), "The GraphicsPipeline handle is null."),
        ["vertex buffer without Vertex usage"] = (k => k.Pass.SetVertexBuffer(0, k.Frames.IdentityTint), typeof(ArgumentException), "RenderPassEncoder.SetVertexBuffer: buffer 'identity tint' lacks Vertex usage (it has Uniform, CopyDestination)."),
        ["index buffer without Index usage"] = (k => k.Pass.SetIndexBuffer(k.Frames.IdentityTint, IndexFormat.Uint16), typeof(ArgumentException), "RenderPassEncoder.SetIndexBuffer: buffer 'identity tint' lacks Index usage (it has Uniform, CopyDestination)."),
        ["attachment without ColorTarget usage"] = (k => Begin(k, new ColorAttachment(k.Device.GetDefaultView(k.Frames.Texture(TextureUsage.Sampled, "sampled only")), LoadOp.Clear, StoreOp.Store)), typeof(ArgumentException), "BeginRenderPass: color attachment 0 is a view of texture 'sampled only', which lacks ColorTarget usage (it has Sampled)."),
        ["attachments with different sample counts"] = (k => DifferentSampleCounts(k), typeof(ArgumentException), "BeginRenderPass: color attachment 1 has 4 sample(s), but the attachments before it have 1; every attachment needs the same count."),
        ["negative bind group index"] = (k => { BindGroupHandle group = k.SampleGroup(); k.Pass.SetBindGroup(-1, group); }, typeof(ArgumentOutOfRangeException), "index ('-1') must be a non-negative value."),
        ["negative vertex slot"] = (k => k.Pass.SetVertexBuffer(-1, Vertices(k)), typeof(ArgumentOutOfRangeException), "slot ('-1') must be a non-negative value."),
        ["negative vertex buffer offset"] = (k => k.Pass.SetVertexBuffer(0, Vertices(k), -4), typeof(ArgumentOutOfRangeException), "offset ('-4') must be a non-negative value."),
        ["negative push-constant offset"] = (k => k.Compute.PushConstants(0, -4), typeof(ArgumentOutOfRangeException), "offset ('-4') must be a non-negative value."),
        ["undefined LoadOp"] = (k => Begin(k, new ColorAttachment(k.Device.GetDefaultView(k.Frames.Target), (LoadOp)9, StoreOp.Store)), typeof(ArgumentOutOfRangeException), "BeginRenderPass: color attachment 0's load or store operation isn't a LoadOp or StoreOp member."),
        ["undefined StoreOp"] = (k => Begin(k, new ColorAttachment(k.Device.GetDefaultView(k.Frames.Target), LoadOp.Clear, (StoreOp)9)), typeof(ArgumentOutOfRangeException), "BeginRenderPass: color attachment 0's load or store operation isn't a LoadOp or StoreOp member."),
        ["undefined IndexFormat"] = (k => k.Pass.SetIndexBuffer(k.Frames.Buffer(64, BufferUsage.Index, "indices"), (IndexFormat)9), typeof(ArgumentOutOfRangeException), "RenderPassEncoder.SetIndexBuffer: the format isn't an IndexFormat member."),
        ["depth clear outside 0 to 1"] = (k => DepthClear(k, 1.5f), typeof(ArgumentOutOfRangeException), "CommandList.BeginRenderPass: the depth attachment's clear depth 1.5 isn't from 0 to 1."),
        ["more color attachments than MaxColorTargets"] = (k => TooManyAttachments(k), typeof(ArgumentOutOfRangeException), "CommandList.BeginRenderPass: 9 color attachments are above the device's MaxColorTargets (8)."),
        ["no color attachment"] = (k => Begin(k), typeof(ArgumentException), "CommandList.BeginRenderPass: a render pass needs at least one color or depth attachment."),

        // Section 10, the frame graph.
        ["two states of one subresource at SubmitFrame"] = (k => TwoStates(k), typeof(InvalidOperationException), "SubmitFrame: a CopyTextureToTexture record uses texture 'one subresource' (mip 0, layer 0) as both CopySource and CopyDestination; one subresource can't be in two states in one pass or copy."),
        ["copy-only transient texture"] = (k => k.Commands.CreateTransientTexture(Transient(TextureUsage.CopySource)), typeof(ArgumentException), "CommandList.CreateTransientTexture: TextureDescription.Usage CopySource (debug name 'transient') has no usage a view can be made for, and a transient texture is used through its default view: include Sampled, Storage, ColorTarget or DepthStencilTarget."),
        ["transient texture loaded"] = (k => TransientLoad(k), typeof(InvalidOperationException), "SubmitFrame: pass 0 loads transient texture 'transient' (mip 0, layer 0) at its first use in the frame, where its content is undefined; use LoadOp.Clear or LoadOp.DontCare there."),

        // Section 11, labels.
        ["empty debug label"] = (k => k.Device.CreateDebugLabel(string.Empty), typeof(ArgumentException), "The value cannot be an empty string. (Parameter 'name')"),
        ["null debug label"] = (k => k.Device.CreateDebugLabel(null!), typeof(ArgumentNullException), "(Parameter 'name')"),

        // Section 12, device lost.
        ["Recover on a device that isn't lost"] = (k => k.Device.Recover(), typeof(InvalidOperationException), "Recover: the device isn't lost."),
        ["RegisterOwner with null"] = (k => k.Device.RegisterOwner(null!), typeof(ArgumentNullException), "(Parameter 'owner')"),

        // Section 13, errors.
        ["ThrowIfLeaks with a live object"] = (k => Leak(k), typeof(GpuResourceLeakException), "Buffer 'leaked'"),

        // Section 14, threading.
        ["call from another thread"] = (k => OtherThread(k), typeof(WrongThreadException), "GraphicsDevice.Statistics was called on managed thread"),

        // The backend interface.
        ["Payload of the wrong type"] = (k => ReadDrawAsDispatch(k), typeof(InvalidOperationException), "A Draw record's payload isn't a DispatchCommand."),
        ["InjectValidationError without Validation"] = (k => InjectWithoutValidation(k, backend: false), typeof(InvalidOperationException), "InjectValidationError: the device was created without Validation, so no layer would catch the violation."),
        ["backend InjectValidationError without validation"] = (k => InjectWithoutValidation(k, backend: true), typeof(InvalidOperationException), "InjectValidationError"),
    };

    internal static readonly Dictionary<string, (Action<PresentingWindow> Act, Type Exception, string Message)> WindowRows = new()
    {
        ["swapchain for a window that has one"] = (w => w.Device.CreateSwapchain(w.Window, new SwapchainOptions { DebugName = "second" }), typeof(InvalidOperationException), "CreateSwapchain: the window already has the live swapchain 'conformance'; destroy it first."),
        ["swapchain waiting for an unsubmitted frame"] = (w => RecreateInFrame(w), typeof(InvalidOperationException), "CreateSwapchain: the window's previous swapchain waits for frame 0, which hasn't been submitted; submit it first."),
        ["swapchain options outside their enums"] = (w => w.Device.CreateSwapchain(w.Window, new SwapchainOptions { PresentMode = (PresentMode)9 }), typeof(ArgumentOutOfRangeException), "CreateSwapchain: the present mode or format isn't a member of its enum."),
        ["swapchain for a disposed window"] = (w => DisposedWindow(w), typeof(ObjectDisposedException), "Cannot access a disposed object."),
        ["Destroy of a swapchain image's texture"] = (w => InFrame(w, (c, image) => w.Device.Destroy(image.Texture)), typeof(InvalidOperationException), "GraphicsDevice.Destroy: Texture 'conformance' is a swapchain image, which its swapchain owns and destroys."),
        ["Destroy of a swapchain image's view"] = (w => InFrame(w, (c, image) => w.Device.Destroy(image.View)), typeof(InvalidOperationException), "GraphicsDevice.Destroy: TextureView 'conformance' is a swapchain image, which its swapchain owns and destroys."),
        ["view of a swapchain image's texture"] = (w => InFrame(w, (c, image) => w.Device.CreateTextureView(new TextureViewDescription { Texture = image.Texture })), typeof(InvalidOperationException), "CreateTextureView: Texture 'conformance' is a swapchain image, which its swapchain owns and destroys."),
        ["second acquire in a frame"] = (w => InFrame(w, (c, image) => c.AcquireSwapchainImage(w.Swapchain, out _)), typeof(InvalidOperationException), "CommandList.AcquireSwapchainImage: swapchain 'conformance' already has an image acquired in frame 0."),
    };

    internal static readonly Dictionary<string, (Action<LostDevice> Act, Type Exception, string Message)> LostRows = new()
    {
        ["Recover with a frame open"] = (r => RecoverInFrame(r), typeof(InvalidOperationException), "Recover: frame 0 is open; submit it first."),
        ["Recover from an owner's OnDeviceLost"] = (r => FromCallback(r, recover: true), typeof(InvalidOperationException), "Recover: a recovery is already running."),
        ["Dispose from an owner's OnDeviceRecreated"] = (r => FromCallback(r, recover: false), typeof(InvalidOperationException), "Dispose: a recovery is running; an owner can't call the device from its callbacks."),
        ["GetFormatSupport after a failed re-creation"] = (r => AfterFailedRecreation(r), typeof(InvalidOperationException), "GetFormatSupport: the device has no backend device (a recovery failed, or it was abandoned after a GPU timeout)."),
        ["InjectValidationError on a lost device"] = (r => InjectWhenLost(r), typeof(InvalidOperationException), "InjectValidationError: the device is lost."),
    };

    public static TheoryData<string> RowNames => new(Rows.Keys);

    public static TheoryData<string> WindowRowNames => new(WindowRows.Keys);

    public static TheoryData<string> LostRowNames => new(LostRows.Keys);

    [Theory]
    [MemberData(nameof(RowNames))]
    public void Documented_Throws(string row) => ConformanceFixture.Run(fixture =>
    {
        (Action<MisuseKit> act, Type exception, string message) = Rows[row];
        using var kit = new MisuseKit(fixture);

        Exception thrown = Assert.Throws(exception, () => act(kit));

        Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
    });

    [Theory]
    [MemberData(nameof(WindowRowNames))]
    public void Window_Throws(string row) => ConformanceFixture.Run(fixture =>
    {
        (Action<PresentingWindow> act, Type exception, string message) = WindowRows[row];
        using var window = PresentingWindow.Open(fixture, output);

        Exception thrown = Assert.Throws(exception, () => act(window));

        Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
    });

    [Theory]
    [MemberData(nameof(LostRowNames))]
    public void Lost_Throws(string row) => ConformanceFixture.Run(fixture =>
    {
        (Action<LostDevice> act, Type exception, string message) = LostRows[row];
        using var lost = LostDevice.Open(fixture);

        Exception thrown = Assert.Throws(exception, () => act(lost));

        Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
        lost.Finish();
    });

    private static void Disposed(MisuseKit k)
    {
        GraphicsDevice device = k.Fixture.CreateDevice(k.Fixture.Options).Value;
        device.Dispose();
        _ = device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Uniform });
    }

    private static void Create(MisuseKit k, GraphicsDeviceOptions options) => _ = GraphicsDevice.Create(k.Fixture.Backend, options);

    private static void ForeignSubmit(MisuseKit k)
    {
        _ = k.Commands;
        GraphicsDevice other = k.Fixture.CreateDevice(k.Fixture.Options).Value;
        Assert.Equal(FrameStatus.Ready, other.BeginFrame(out CommandList foreign));
        try
        {
            _ = k.Device.SubmitFrame(foreign);
        }
        finally
        {
            Assert.Equal(FrameStatus.Ready, other.SubmitFrame(foreign));
        }
    }

    private static void StaleCopy(MisuseKit k)
    {
        BufferHandle gone = Uploads.UploadKit.CreateBuffer(k.Device, 64, BufferUsage.CopySource, "gone");
        k.Device.Destroy(gone);
        k.Commands.CopyBufferToBuffer(new BufferCopy { Source = gone, Destination = k.Frames.Readback(), Size = 4 });
    }

    private static TextureBufferCopy TargetCopy(MisuseKit k) => new()
    {
        Texture = new TextureLocation(k.Frames.Target),
        Region = new TextureRegion(0, 0, FrameKit.Extent, FrameKit.Extent),
        Buffer = k.Frames.Readback(),
        BytesPerRow = FrameKit.Pitch,
    };

    private static void TextureCopyAcrossFormats(MisuseKit k)
    {
        TextureHandle destination = k.Texture(new TextureDescription { Format = TextureFormat.Rgba16Float, Width = FrameKit.Extent, Height = FrameKit.Extent, Usage = TextureUsage.CopyDestination, DebugName = "half float" });
        k.Commands.CopyTextureToTexture(new TextureCopy { Source = new TextureLocation(k.Frames.Target), SourceRegion = new TextureRegion(0, 0, 4, 4), Destination = new TextureLocation(destination) });
    }

    private static RenderPassEncoder HalfFloatPass(MisuseKit k)
    {
        TextureHandle target = k.Texture(new TextureDescription { Format = TextureFormat.Rgba16Float, Width = FrameKit.Extent, Height = FrameKit.Extent, Usage = TextureUsage.ColorTarget, DebugName = "half float target" });
        return Begin(k, new ColorAttachment(k.Device.GetDefaultView(target), LoadOp.Clear, StoreOp.Store));
    }

    private static void NoVertexBuffer(MisuseKit k)
    {
        BindGroupHandle group = k.SampleGroup();
        GraphicsPipelineHandle pipeline = k.Frames.SamplePipeline(TextureFormat.Rgba8Unorm);
        RenderPassEncoder pass = k.EmptyPass;
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, group);
        pass.Draw(new DrawArguments(6));
    }

    private static void SampledAttachment(MisuseKit k)
    {
        TextureHandle texture = k.Frames.Texture(TextureUsage.ColorTarget | TextureUsage.Sampled, "drawn and sampled");
        BindGroupHandle group = k.Frames.SampleGroup(texture, new BufferBinding(k.Frames.IdentityTint), "samples the attachment");
        RenderPassEncoder pass = k.Frames.BeginSample(k.Commands, k.Device.GetDefaultView(texture));
        try
        {
            pass.SetBindGroup(0, group);
        }
        finally
        {
            pass.End();
        }
    }

    private static void FrameGroupClosedInPass(MisuseKit k)
    {
        k.Commands.PushDebugGroup(k.Label);
        try
        {
            k.EmptyPass.PopDebugGroup();
        }
        finally
        {
            k.EndPass();
            k.Commands.PopDebugGroup();
        }
    }

    // Begins a render pass on the attachments (none when empty); the kit ends it.
    private static RenderPassEncoder Begin(MisuseKit k, params ColorAttachment[] attachments)
    {
        RenderPassEncoder pass = k.Commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = attachments });
        k.EndPassOnDispose(pass);
        return pass;
    }

    private static void DifferentSampleCounts(MisuseKit k)
    {
        TextureHandle multisampled = k.Texture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = FrameKit.Extent, Height = FrameKit.Extent, SampleCount = 4, Usage = TextureUsage.ColorTarget, DebugName = "4x" });
        _ = Begin(k, new ColorAttachment(k.Device.GetDefaultView(k.Frames.Target), LoadOp.Clear, StoreOp.Store), new ColorAttachment(k.Device.GetDefaultView(multisampled), LoadOp.Clear, StoreOp.Store));
    }

    private static BufferHandle Vertices(MisuseKit k) => k.Frames.Buffer(64, BufferUsage.Vertex, "vertices");

    private static void DepthClear(MisuseKit k, float clear)
    {
        TextureHandle depth = k.Texture(new TextureDescription { Format = TextureFormat.Depth16Unorm, Width = FrameKit.Extent, Height = FrameKit.Extent, Usage = TextureUsage.DepthStencilTarget, DebugName = "depth" });
        RenderPassEncoder pass = k.Commands.BeginRenderPass(new RenderPassDescription
        {
            ColorAttachments = [new ColorAttachment(k.Device.GetDefaultView(k.Frames.Target), LoadOp.Clear, StoreOp.Store)],
            Depth = new DepthAttachment(k.Device.GetDefaultView(depth), LoadOp.Clear, StoreOp.Store, clear),
        });
        k.EndPassOnDispose(pass);
    }

    private static void TooManyAttachments(MisuseKit k)
    {
        var attachments = new ColorAttachment[k.Device.Capabilities.Limits.MaxColorTargets + 1];
        Array.Fill(attachments, new ColorAttachment(k.Device.GetDefaultView(k.Frames.Target), LoadOp.Clear, StoreOp.Store));
        _ = Begin(k, attachments);
    }

    // A copy between two regions of one subresource is refused at SubmitFrame, and the frame stays open, so it runs on a
    // device of its own, disposed with that frame still open (nothing in it reaches the GPU).
    private static void TwoStates(MisuseKit k)
    {
        GraphicsDevice device = k.Fixture.CreateDevice(k.Fixture.Options).Value;
        TextureHandle texture = PassKitCreated(device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 64, Height = 64, Usage = TextureUsage.CopySource | TextureUsage.CopyDestination, DebugName = "one subresource" }));
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        commands.CopyTextureToTexture(new TextureCopy { Source = new TextureLocation(texture), SourceRegion = new TextureRegion(0, 0, 16, 16), Destination = new TextureLocation(texture), DestinationX = 32, DestinationY = 32 });
        device.Destroy(texture);
        try
        {
            _ = device.SubmitFrame(commands);
        }
        finally
        {
            device.Dispose();
        }
    }

    private static TextureDescription Transient(TextureUsage usage) =>
        new() { Format = TextureFormat.Rgba8Unorm, Width = FrameKit.Extent, Height = FrameKit.Extent, Usage = usage, DebugName = "transient" };

    // A first use that loads a transient texture is refused at SubmitFrame, and the frame stays open, so it runs on a
    // device of its own, disposed with that frame still open.
    private static void TransientLoad(MisuseKit k)
    {
        GraphicsDevice device = k.Fixture.CreateDevice(k.Fixture.Options).Value;
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        TextureHandle transient = PassKitCreated(commands.CreateTransientTexture(Transient(TextureUsage.ColorTarget)));
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(device.GetDefaultView(transient), LoadOp.Load, StoreOp.Store)] }).End();
        try
        {
            _ = device.SubmitFrame(commands);
        }
        finally
        {
            device.Dispose();
        }
    }

    private static void Leak(MisuseKit k)
    {
        BufferHandle leaked = Uploads.UploadKit.CreateBuffer(k.Device, 64, BufferUsage.Uniform, "leaked");
        try
        {
            k.Device.ThrowIfLeaks();
        }
        finally
        {
            k.Device.Destroy(leaked);
        }
    }

    private static void OtherThread(MisuseKit k)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                _ = k.Device.Statistics;
            }
            catch (Exception exception)
            {
                caught = exception;
            }
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "the other thread didn't finish");
        if (caught is not null)
        {
            ExceptionDispatchInfo.Throw(caught);
        }
    }

    private static void RecreateInFrame(PresentingWindow w)
    {
        Assert.Equal(FrameStatus.Ready, w.Device.BeginFrame(out CommandList commands));
        w.Device.Destroy(w.Swapchain);
        w.Swapchain = default;
        try
        {
            _ = w.Device.CreateSwapchain(w.Window, new SwapchainOptions { DebugName = "too soon" });
        }
        finally
        {
            Assert.Equal(FrameStatus.Ready, w.Device.SubmitFrame(commands));
        }
    }

    private static void DisposedWindow(PresentingWindow w)
    {
        Platform.IWindow second = PresentingWindow.CreateWindow(w.Platform).Value;
        second.Dispose();
        _ = w.Device.CreateSwapchain(second, new SwapchainOptions { DebugName = "disposed window" });
    }

    // Runs a frame that acquires the window's image (it must come), then the misuse, then submits.
    private static void InFrame(PresentingWindow w, Action<CommandList, SwapchainImage> misuse)
    {
        _ = w.Platform.PumpEvents();
        Assert.Equal(FrameStatus.Ready, w.Device.BeginFrame(out CommandList commands));
        try
        {
            AcquireStatus status = commands.AcquireSwapchainImage(w.Swapchain, out SwapchainImage image);
            Assert.True(status is AcquireStatus.Acquired or AcquireStatus.Recreated, status.ToString());
            misuse(commands, image);
        }
        finally
        {
            Assert.Equal(FrameStatus.Ready, w.Device.SubmitFrame(commands));
        }
    }

    // Loses the device at a buffer creation, through the fault seam.
    // One Draw record, written as the front end writes it, read back as another kind's payload.
    private static void ReadDrawAsDispatch(MisuseKit k)
    {
        using var writer = new CommandWriter(k.Fixture.Allocator);
        writer.Append(CommandKind.Draw, new DrawCommand { Arguments = new DrawArguments(3) });
        var reader = new CommandReader(writer.Written);
        Assert.True(reader.MoveNext());
        _ = reader.Payload<DispatchCommand>();
    }

    // A device created without Validation, through a CountingBackend so the row can reach the backend device's own
    // member as well as the front end's. The note promises the backend only the exception type, so its row pins that
    // and the member's name.
    private static void InjectWithoutValidation(MisuseKit k, bool backend)
    {
        var counting = new CountingBackend(k.Fixture.Backend);
        GraphicsDevice device = GraphicsDevice.Create(counting, k.Fixture.Options with { Validation = false }).Value;
        try
        {
            if (backend)
            {
                counting.Device!.InjectValidationError();
            }
            else
            {
                device.InjectValidationError();
            }
        }
        finally
        {
            device.Dispose();
        }
    }

    private static void InjectWhenLost(LostDevice r)
    {
        LoseAtCreation(r);
        try
        {
            r.Device.InjectValidationError();
        }
        finally
        {
            Assert.True(r.Device.Recover().IsSuccess);
        }
    }

    private static void LoseAtCreation(LostDevice r)
    {
        r.Device.Faults.InjectLoss(Internal.FaultSeam.Operation.CreateBuffer, 1, new EngineError(ErrorKind.Unavailable, "injected loss", LossCode));
        r.Log.ExpectLossLine("CreateBuffer");
        Assert.Equal(ErrorKind.Unavailable, r.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Uniform }).Error.Kind);
    }

    private static void RecoverInFrame(LostDevice r)
    {
        LoseAtCreation(r);
        _ = r.Device.BeginFrame(out CommandList commands);
        try
        {
            _ = r.Device.Recover();
        }
        finally
        {
            Assert.Equal(FrameStatus.DeviceLost, r.Device.SubmitFrame(commands));
            Assert.True(r.Device.Recover().IsSuccess);
        }
    }

    private static void FromCallback(LostDevice r, bool recover)
    {
        var owner = new MisbehavingOwner(recover);
        GpuOwnerRegistration registration = r.Device.RegisterOwner(owner);
        LoseAtCreation(r);
        try
        {
            _ = r.Device.Recover();
        }
        finally
        {
            registration.Dispose();
            if (r.Device.IsLost)
            {
                Assert.True(r.Device.Recover().IsSuccess);
            }
        }
    }

    // The backend refuses the recovery's new device, so the device stays lost with no backend device.
    private static void AfterFailedRecreation(LostDevice r)
    {
        LoseAtCreation(r);
        r.Backend.RefuseNextDevice = true;
        Assert.False(r.Device.Recover().IsSuccess);
        try
        {
            _ = r.Device.GetFormatSupport(TextureFormat.Rgba8Unorm);
        }
        finally
        {
            Assert.True(r.Device.Recover().IsSuccess);
        }
    }

    // Creates a persistent group of the sample layout over a sampled texture's default view with the given entries.
    private static void Group(MisuseKit k, Func<MisuseKit, TextureViewHandle, BindGroupEntry[]> entries)
    {
        BindGroupEntry[] made = entries(k, k.Device.GetDefaultView(k.Frames.Texture(TextureUsage.Sampled, "bound")));
        _ = k.Device.CreateBindGroup(new BindGroupDescription { Layout = k.Frames.SampleLayout, Entries = made, DebugName = "misused group" });
    }

    private static T PassKitCreated<T>(Result<T> result) => Passes.PassKit.Created(result);

    // An owner that calls Recover from OnDeviceLost, or Dispose from OnDeviceRecreated.
    private sealed class MisbehavingOwner(bool recover) : IGpuResourceOwner
    {
        public void OnDeviceLost(GraphicsDevice device)
        {
            if (recover)
            {
                _ = device.Recover();
            }
        }

        public Result OnDeviceRecreated(GraphicsDevice device)
        {
            if (!recover)
            {
                device.Dispose();
            }

            return Result.Success;
        }
    }
}
