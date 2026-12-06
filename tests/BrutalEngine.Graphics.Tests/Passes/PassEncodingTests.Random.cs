using System;
using System.Collections.Generic;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.Graphics.Tests.FrameGraph;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <content>
/// Random valid pass sequences, recorded and read back against a model of what each call records. The samples come from
/// a fixed seed, one PCG stream per sample, so every run checks the same sequences and a failure names its stream.
/// </content>
public sealed partial class PassEncodingTests
{
    private const ulong SequenceSeed = 0x0119_5EED_9A55_0001;
    private const int SequenceSamples = 60;

    [Fact]
    public void RandomValidSequences_RoundTrip()
    {
        int reachedDraws = 0;
        int reachedLayoutChanges = 0;
        int reachedWide = 0;
        Gen<int[]> sequences = Gen.Int[0, 999].Array[1, 80];

        // Each value picks one of the calls valid in the model's state (value modulo their count) and its argument.
        for (uint stream = 0; stream < SequenceSamples; stream++)
        {
            int[] values = sequences.Generate(new PCG(stream, SequenceSeed), null, out _);
            try
            {
                // A fixture per sample, so each device's leak report at disposal has its own log.
                using var fixture = new DeviceFixture();
                fixture.Script.RecordPlans = true;
                GraphicsDevice device = fixture.Create();
                var kit = new PassKit(device);
                BackendObjectTable ids = fixture.BackendDevice.Objects;
                var model = new Model(kit, ids);
                _ = device.BeginFrame(out CommandList commands);
                model.Commands = commands;
                foreach (int value in values)
                {
                    model.Step(value);
                }

                model.Finish();
                _ = device.SubmitFrame(commands);

                var reader = new CommandReader(PlanStream.WithoutBarriers(fixture.BackendDevice.Plans[^1].Commands));
                var actual = new List<(CommandKind, long)>();
                while (reader.MoveNext())
                {
                    actual.Add((reader.Kind, Key(reader)));
                }

                Assert.Equal(model.Expected, actual);
                reachedDraws += model.Draws;
                reachedLayoutChanges += model.LayoutChanges;
                reachedWide += model.WideDraws;
            }
            catch (Exception exception)
            {
                throw new XunitException($"Sequence {stream} (PCG stream {stream}, seed 0x{SequenceSeed:X}) failed: [{string.Join(", ", values)}]", exception);
            }
        }

        // The generator reaches draws, dispatches, layout changes that drop bound groups, and draws with the third
        // group and the second vertex buffer.
        Assert.True(reachedDraws > 0);
        Assert.True(reachedLayoutChanges > 0);
        Assert.True(reachedWide > 0);
    }

    // One field per kind that the model predicts: the resolved id, slot, offset or count the call was given.
    private static long Key(CommandReader reader) => reader.Kind switch
    {
        CommandKind.BeginRenderPass => reader.Payload<BeginRenderPassCommand>().ColorCount,
        CommandKind.SetPipeline => (long)reader.Payload<SetPipelineCommand>().Pipeline,
        CommandKind.SetBindGroup => ((long)reader.Payload<SetBindGroupCommand>().BindGroup * 10) + reader.Payload<SetBindGroupCommand>().Index,
        CommandKind.SetVertexBuffer => reader.Payload<SetVertexBufferCommand>().Offset,
        CommandKind.SetIndexBuffer => reader.Payload<SetIndexBufferCommand>().Offset,
        CommandKind.SetViewport => (long)reader.Payload<SetViewportCommand>().Viewport.X,
        CommandKind.SetScissor => reader.Payload<SetScissorCommand>().Scissor.X,
        CommandKind.PushConstants => reader.Payload<PushConstantsCommand>().Offset,
        CommandKind.Draw => reader.Payload<DrawCommand>().Arguments.VertexCount,
        CommandKind.DrawIndexed => reader.Payload<DrawIndexedCommand>().Arguments.IndexCount,
        CommandKind.Dispatch => reader.Payload<DispatchCommand>().GroupCountX,
        CommandKind.PushDebugGroup or CommandKind.PopDebugGroup => reader.Payload<DebugGroupCommand>().Label.Value.Index,
        _ => 0,
    };

    /// <summary>What the calls should record: tracks the open pass, the bound state and the open debug groups.</summary>
    private sealed class Model(PassKit kit, BackendObjectTable ids)
    {
        private readonly List<Action<int>> _valid = [];
        private RenderPassEncoder _render;
        private ComputePassEncoder _compute;
        private int _pass; // 0 none, 1 render, 2 compute
        private PipelineLayoutHandle _layout;
        private bool _pipeline;
        private int _groupCount;
        private int _vertexCount;
        private readonly bool[] _groups = new bool[3];
        private readonly bool[] _vertexSlots = new bool[2];
        private bool _indices;
        private readonly Stack<DebugLabel> _frameGroups = new();
        private readonly Stack<DebugLabel> _passGroups = new();

        public CommandList Commands { get; set; }

        public List<(CommandKind, long)> Expected { get; } = [];

        public int Draws { get; private set; }

        public int LayoutChanges { get; private set; }

        public int WideDraws { get; private set; }

        public void Step(int value)
        {
            _valid.Clear();
            switch (_pass)
            {
                case 0:
                    _valid.Add(_ => { _render = Commands.BeginRenderPass(kit.Pass()); Open(1, CommandKind.BeginRenderPass, 1); });
                    _valid.Add(_ => { _compute = Commands.BeginComputePass(kit.Label); Open(2, CommandKind.BeginComputePass, 0); });
                    _valid.Add(_ => Push(_frameGroups, l => Commands.PushDebugGroup(l)));
                    AddIf(_frameGroups.Count > 0, _ => Pop(_frameGroups, Commands.PopDebugGroup));
                    break;
                case 1:
                    _valid.Add(v => SetGraphics(v % 5));
                    AddIf(_pipeline, v => SetGroup(v % _groupCount, kit.Textures, (i, g) => _render.SetBindGroup(i, g)));
                    // Outside the valid sequences: a group sampling the pass's attachment is refused and changes nothing.
                    AddIf(_pipeline, _ => Assert.Throws<InvalidOperationException>(() => _render.SetBindGroup(0, kit.AttachmentGroup)));
                    _valid.Add(v => { _render.SetVertexBuffer(v % 2, kit.Vertices, v % 64); _vertexSlots[v % 2] = true; Expected.Add((CommandKind.SetVertexBuffer, v % 64)); });
                    _valid.Add(v => { _render.SetIndexBuffer(kit.Indices, IndexFormat.Uint16, v % 32); _indices = true; Expected.Add((CommandKind.SetIndexBuffer, v % 32)); });
                    _valid.Add(v => { _render.SetViewport(new Viewport(v % 50, 0, 8, 8)); Expected.Add((CommandKind.SetViewport, v % 50)); });
                    _valid.Add(v => { _render.SetScissor(new ScissorRect(v % 40, 0, 4, 4)); Expected.Add((CommandKind.SetScissor, v % 40)); });
                    AddIf(_pipeline, v => { _render.PushConstants(v, v % 13); Expected.Add((CommandKind.PushConstants, v % 13)); });
                    AddIf(Drawable, v => { _render.Draw(new DrawArguments(v + 1)); Drawn(); Expected.Add((CommandKind.Draw, v + 1)); });
                    AddIf(Drawable && _indices, v => { _render.DrawIndexed(new DrawIndexedArguments(v + 2)); Drawn(); Expected.Add((CommandKind.DrawIndexed, v + 2)); });
                    _valid.Add(_ => Push(_passGroups, l => _render.PushDebugGroup(l)));
                    AddIf(_passGroups.Count > 0, _ => Pop(_passGroups, _render.PopDebugGroup));
                    AddIf(_passGroups.Count == 0, _ => { _render.End(); Close(CommandKind.EndRenderPass); });
                    break;
                default:
                    _valid.Add(v => SetCompute(v % 2 == 0 ? kit.OtherCompute : kit.Compute, v % 2 == 0 ? kit.OtherLayout : kit.Layout));
                    // A compute pass has no attachments, so the group sampling the render passes' attachment is valid here.
                    AddIf(_pipeline, v => SetGroup(v % 2, v % 3 == 0 ? kit.AttachmentGroup : kit.Textures, (i, g) => _compute.SetBindGroup(i, g)));
                    AddIf(_pipeline, v => { _compute.PushConstants((short)v, v % 15); Expected.Add((CommandKind.PushConstants, v % 15)); });
                    AddIf(_pipeline && _groups[0] && _groups[1], v => { _compute.Dispatch(v + 1); Draws++; Expected.Add((CommandKind.Dispatch, v + 1)); });
                    _valid.Add(_ => { _compute.End(); Close(CommandKind.EndComputePass); });
                    break;
            }

            // The quotient, not the value, picks the argument, so the argument doesn't depend on the call's position.
            _valid[value % _valid.Count](value / _valid.Count);
        }

        public void Finish()
        {
            while (_passGroups.Count > 0)
            {
                Pop(_passGroups, _render.PopDebugGroup);
            }

            if (_pass == 1)
            {
                _render.End();
                Close(CommandKind.EndRenderPass);
            }
            else if (_pass == 2)
            {
                _compute.End();
                Close(CommandKind.EndComputePass);
            }

            while (_frameGroups.Count > 0)
            {
                Pop(_frameGroups, Commands.PopDebugGroup);
            }
        }

        private bool Drawable => _pipeline && Array.TrueForAll(_groups[.._groupCount], bound => bound) && Array.TrueForAll(_vertexSlots[.._vertexCount], bound => bound);

        private void Drawn()
        {
            Draws++;
            WideDraws += _groupCount == 3 || _vertexCount == 2 ? 1 : 0;
        }

        private void AddIf(bool valid, Action<int> call)
        {
            if (valid)
            {
                _valid.Add(call);
            }
        }

        private void Open(int pass, CommandKind kind, long key)
        {
            (_pass, _pipeline, _indices) = (pass, false, false);
            Array.Clear(_groups);
            Array.Clear(_vertexSlots);
            Expected.Add((kind, key));
        }

        private void Close(CommandKind kind)
        {
            _pass = 0;
            Expected.Add((kind, 0));
        }

        // The five graphics pipelines: their layout, group count and vertex buffer count.
        private void SetGraphics(int choice)
        {
            (GraphicsPipelineHandle pipeline, PipelineLayoutHandle layout, int groups, int vertexBuffers) = choice switch
            {
                0 => (kit.Stranger, kit.OtherLayout, 2, 1),
                1 => (kit.Sibling, kit.Layout, 2, 1),
                2 => (kit.Pipeline, kit.Layout, 2, 1),
                3 => (kit.TwoVertexPipeline, kit.Layout, 2, 2),
                _ => (kit.WidePipeline, kit.WideLayout, 3, 1),
            };
            _render.SetPipeline(pipeline);
            Bound(layout, (long)ids.GetId(pipeline), groups, vertexBuffers);
        }

        private void SetCompute(ComputePipelineHandle pipeline, PipelineLayoutHandle layout)
        {
            _compute.SetPipeline(pipeline);
            Bound(layout, (long)ids.GetId(pipeline), 2, 0);
        }

        // A different layout handle forgets every bound group; the same one keeps them.
        private void Bound(PipelineLayoutHandle layout, long id, int groups, int vertexBuffers)
        {
            if (_pipeline && layout != _layout)
            {
                LayoutChanges += Array.Exists(_groups, bound => bound) ? 1 : 0;
                Array.Clear(_groups);
            }

            (_pipeline, _layout, _groupCount, _vertexCount) = (true, layout, groups, vertexBuffers);
            Expected.Add((CommandKind.SetPipeline, id));
        }

        // Index 0 gets the texture group given; indices 1 and 2 the uniform group.
        private void SetGroup(int index, BindGroupHandle textures, Action<int, BindGroupHandle> bind)
        {
            BindGroupHandle group = index == 0 ? textures : kit.UniformGroup;
            bind(index, group);
            _groups[index] = true;
            Expected.Add((CommandKind.SetBindGroup, ((long)ids.GetId(group) * 10) + index));
        }

        private void Push(Stack<DebugLabel> groups, Action<DebugLabel> push)
        {
            DebugLabel label = (_frameGroups.Count + _passGroups.Count) % 2 == 0 ? kit.Label : kit.Inner;
            push(label);
            groups.Push(label);
            Expected.Add((CommandKind.PushDebugGroup, label.Value.Index));
        }

        private void Pop(Stack<DebugLabel> groups, Action pop)
        {
            pop();
            Expected.Add((CommandKind.PopDebugGroup, groups.Pop().Value.Index));
        }
    }
}
