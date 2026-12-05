using System.Collections.Generic;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Tests.Device;
using CsCheck;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <content>Random valid pass sequences, recorded and read back against a model of what each call records.</content>
public sealed partial class PassEncodingTests
{
    [Fact]
    public void RandomValidSequences_RoundTrip()
    {
        int reachedDraws = 0;
        int reachedLayoutChanges = 0;

        // Each value picks one of the calls valid in the model's state (value modulo their count) and its argument.
        Gen.Int[0, 999].Array[1, 80].Sample(
            values =>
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

                var reader = new CommandReader(fixture.BackendDevice.Plans[^1].Commands);
                var actual = new List<(CommandKind, long)>();
                while (reader.MoveNext())
                {
                    actual.Add((reader.Kind, Key(reader)));
                }

                Assert.Equal(model.Expected, actual);
                reachedDraws += model.Draws;
                reachedLayoutChanges += model.LayoutChanges;
            },
            iter: 60,
            threads: 1);

        // The generator reaches draws, dispatches and layout changes that drop bound groups.
        Assert.True(reachedDraws > 0);
        Assert.True(reachedLayoutChanges > 0);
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
        private readonly List<System.Action<int>> _valid = [];
        private RenderPassEncoder _render;
        private ComputePassEncoder _compute;
        private int _pass; // 0 none, 1 render, 2 compute
        private PipelineLayoutHandle _layout;
        private bool _pipeline;
        private readonly bool[] _groups = new bool[2];
        private bool _vertices;
        private bool _indices;
        private readonly Stack<DebugLabel> _frameGroups = new();
        private readonly Stack<DebugLabel> _passGroups = new();

        public CommandList Commands { get; set; }

        public List<(CommandKind, long)> Expected { get; } = [];

        public int Draws { get; private set; }

        public int LayoutChanges { get; private set; }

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
                    _valid.Add(v => SetGraphics(v % 3 == 0 ? kit.Stranger : v % 3 == 1 ? kit.Sibling : kit.Pipeline, v % 3 == 0 ? kit.OtherLayout : kit.Layout));
                    AddIf(_pipeline, v => SetGroup(v % 2, (i, g) => _render.SetBindGroup(i, g)));
                    _valid.Add(v => { _render.SetVertexBuffer(0, kit.Vertices, v % 64); _vertices = true; Expected.Add((CommandKind.SetVertexBuffer, v % 64)); });
                    _valid.Add(v => { _render.SetIndexBuffer(kit.Indices, IndexFormat.Uint16, v % 32); _indices = true; Expected.Add((CommandKind.SetIndexBuffer, v % 32)); });
                    _valid.Add(v => { _render.SetViewport(new Viewport(v % 50, 0, 8, 8)); Expected.Add((CommandKind.SetViewport, v % 50)); });
                    _valid.Add(v => { _render.SetScissor(new ScissorRect(v % 40, 0, 4, 4)); Expected.Add((CommandKind.SetScissor, v % 40)); });
                    AddIf(_pipeline, v => { _render.PushConstants(v, v % 13); Expected.Add((CommandKind.PushConstants, v % 13)); });
                    AddIf(Drawable, v => { _render.Draw(new DrawArguments(v + 1)); Draws++; Expected.Add((CommandKind.Draw, v + 1)); });
                    AddIf(Drawable && _indices, v => { _render.DrawIndexed(new DrawIndexedArguments(v + 2)); Draws++; Expected.Add((CommandKind.DrawIndexed, v + 2)); });
                    _valid.Add(_ => Push(_passGroups, l => _render.PushDebugGroup(l)));
                    AddIf(_passGroups.Count > 0, _ => Pop(_passGroups, _render.PopDebugGroup));
                    AddIf(_passGroups.Count == 0, _ => { _render.End(); Close(CommandKind.EndRenderPass); });
                    break;
                default:
                    _valid.Add(v => SetCompute(v % 2 == 0 ? kit.OtherCompute : kit.Compute, v % 2 == 0 ? kit.OtherLayout : kit.Layout));
                    AddIf(_pipeline, v => SetGroup(v % 2, (i, g) => _compute.SetBindGroup(i, g)));
                    AddIf(_pipeline, v => { _compute.PushConstants((short)v, v % 15); Expected.Add((CommandKind.PushConstants, v % 15)); });
                    AddIf(_pipeline && _groups[0] && _groups[1], v => { _compute.Dispatch(v + 1); Draws++; Expected.Add((CommandKind.Dispatch, v + 1)); });
                    _valid.Add(_ => { _compute.End(); Close(CommandKind.EndComputePass); });
                    break;
            }

            _valid[value % _valid.Count](value);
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

        private bool Drawable => _pipeline && _groups[0] && _groups[1] && _vertices;

        private void AddIf(bool valid, System.Action<int> call)
        {
            if (valid)
            {
                _valid.Add(call);
            }
        }

        private void Open(int pass, CommandKind kind, long key)
        {
            (_pass, _pipeline, _vertices, _indices) = (pass, false, false, false);
            _groups[0] = _groups[1] = false;
            Expected.Add((kind, key));
        }

        private void Close(CommandKind kind)
        {
            _pass = 0;
            Expected.Add((kind, 0));
        }

        private void SetGraphics(GraphicsPipelineHandle pipeline, PipelineLayoutHandle layout)
        {
            _render.SetPipeline(pipeline);
            Bound(layout, (long)ids.GetId(pipeline));
        }

        private void SetCompute(ComputePipelineHandle pipeline, PipelineLayoutHandle layout)
        {
            _compute.SetPipeline(pipeline);
            Bound(layout, (long)ids.GetId(pipeline));
        }

        // A different layout handle forgets every bound group; the same one keeps them.
        private void Bound(PipelineLayoutHandle layout, long id)
        {
            if (_pipeline && layout != _layout)
            {
                LayoutChanges += _groups[0] || _groups[1] ? 1 : 0;
                _groups[0] = _groups[1] = false;
            }

            (_pipeline, _layout) = (true, layout);
            Expected.Add((CommandKind.SetPipeline, id));
        }

        private void SetGroup(int index, System.Action<int, BindGroupHandle> bind)
        {
            BindGroupHandle group = index == 0 ? kit.Textures : kit.UniformGroup;
            bind(index, group);
            _groups[index] = true;
            Expected.Add((CommandKind.SetBindGroup, ((long)ids.GetId(group) * 10) + index));
        }

        private void Push(Stack<DebugLabel> groups, System.Action<DebugLabel> push)
        {
            DebugLabel label = (_frameGroups.Count + _passGroups.Count) % 2 == 0 ? kit.Label : kit.Inner;
            push(label);
            groups.Push(label);
            Expected.Add((CommandKind.PushDebugGroup, label.Value.Index));
        }

        private void Pop(Stack<DebugLabel> groups, System.Action pop)
        {
            pop();
            Expected.Add((CommandKind.PopDebugGroup, groups.Pop().Value.Index));
        }
    }
}
