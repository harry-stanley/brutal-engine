using System;
using System.Collections.Generic;
using BrutalEngine.Graphics.Conformance.FrameGraph;
using BrutalEngine.Graphics.Conformance.Passes;
using BrutalEngine.Graphics.Conformance.Shaders;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Misuse;

/// <summary>
/// What a misuse row needs on the fixture's device: a <see cref="FrameKit"/> (sample pipeline, layouts, target), a
/// compute pipeline with an 88-byte push range, a frame and a pass opened on first use, and textures and buffers made
/// for the row. <see cref="Dispose"/> ends an open pass, submits an open frame and destroys everything it made, so a row
/// that throws mid-frame leaves the device clean for the fixture's rules.
/// </summary>
/// <remarks>Made, used and disposed on the test's thread.</remarks>
internal sealed class MisuseKit : IDisposable
{
    private readonly List<TextureHandle> _textures = [];
    private readonly ShaderModuleHandle _computeModule;
    private readonly PipelineLayoutHandle _computeLayout;
    private CommandList _commands;
    private bool _frameOpen;
    private RenderPassEncoder _pass;
    private ComputePassEncoder _compute;
    private int _openPass;

    public MisuseKit(ConformanceFixture fixture)
    {
        Fixture = fixture;
        Device = fixture.Device;
        Frames = new FrameKit(Device);
        _computeModule = PassKit.Created(Device.CreateShaderModule(ConformanceShaders.Module(ConformanceShaders.Compute)));
        _computeLayout = PassKit.Created(Device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { Frames.StorageLayout }, PushConstants = new PushConstantRange(ShaderStages.Compute, 88), DebugName = "misuse compute layout" }));
        ComputePipeline = PassKit.Created(Device.CreateComputePipeline(new ComputePipelineDescription { Layout = _computeLayout, Compute = new ShaderStage(_computeModule, "main"), DebugName = "misuse compute" }));
        Label = Device.CreateDebugLabel("misuse");
    }

    public ConformanceFixture Fixture { get; }

    public GraphicsDevice Device { get; }

    public FrameKit Frames { get; }

    /// <summary>Gets a compute pipeline whose layout has the storage group and an 88-byte push-constant range.</summary>
    public ComputePipelineHandle ComputePipeline { get; }

    /// <summary>Gets a debug label.</summary>
    public DebugLabel Label { get; }

    /// <summary>Gets the open frame's command list, beginning a frame on first use.</summary>
    public CommandList Commands
    {
        get
        {
            if (!_frameOpen)
            {
                Assert.Equal(FrameStatus.Ready, Device.BeginFrame(out _commands));
                _frameOpen = true;
            }

            return _commands;
        }
    }

    /// <summary>Gets a render pass on the target with the sample pipeline and the quad bound and no bind group, opened on first use.</summary>
    public RenderPassEncoder Pass => _openPass == 1 ? _pass : Open(Frames.BeginSample(Commands));

    /// <summary>Gets a render pass on the target with nothing bound, opened on first use.</summary>
    public RenderPassEncoder EmptyPass => _openPass == 1 ? _pass : Open(Commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(Device.GetDefaultView(Frames.Target), LoadOp.Clear, StoreOp.Store)] }));

    /// <summary>Gets a compute pass with <see cref="ComputePipeline"/> set, opened on first use.</summary>
    public ComputePassEncoder Compute
    {
        get
        {
            if (_openPass != 2)
            {
                _compute = Commands.BeginComputePass();
                _openPass = 2;
                _compute.SetPipeline(ComputePipeline);
            }

            return _compute;
        }
    }

    /// <summary>Gets a persistent sample group over a sampled texture's default view and the identity tint.</summary>
    public BindGroupHandle SampleGroup() => Frames.SampleGroup(Frames.Texture(TextureUsage.Sampled, "misuse sampled"), new BufferBinding(Frames.IdentityTint));

    /// <summary>Creates a texture that <see cref="Dispose"/> destroys; creation must succeed.</summary>
    public TextureHandle Texture(TextureDescription description)
    {
        TextureHandle texture = PassKit.Created(Device.CreateTexture(description));
        _textures.Add(texture);
        return texture;
    }

    /// <summary>Takes a render pass the row began itself as the open pass, so <see cref="EndPass"/> ends it.</summary>
    public void EndPassOnDispose(RenderPassEncoder pass) => Open(pass);

    /// <summary>Ends the open pass, if any.</summary>
    public void EndPass()
    {
        if (_openPass == 1)
        {
            _pass.End();
        }
        else if (_openPass == 2)
        {
            _compute.End();
        }

        _openPass = 0;
    }

    /// <summary>Ends the open pass and submits the open frame, which must be <see cref="FrameStatus.Ready"/>.</summary>
    public void Submit()
    {
        EndPass();
        if (_frameOpen)
        {
            _frameOpen = false;
            Assert.Equal(FrameStatus.Ready, Device.SubmitFrame(_commands));
        }
    }

    public void Dispose()
    {
        Submit();
        foreach (TextureHandle texture in _textures)
        {
            Device.Destroy(texture);
        }

        Device.Destroy(ComputePipeline);
        Device.Destroy(_computeLayout);
        Device.Destroy(_computeModule);
        Frames.Dispose();
    }

    private RenderPassEncoder Open(RenderPassEncoder pass)
    {
        (_pass, _openPass) = (pass, 1);
        return pass;
    }
}
