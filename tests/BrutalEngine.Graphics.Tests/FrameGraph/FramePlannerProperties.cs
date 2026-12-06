using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>
/// For random frames of passes, copies, uploads and acquired images, a checker with its own view of every resource walks
/// each plan: every access is preceded by a transition into a compatible state, no transition is redundant, and hazards
/// (any write after or before another access) always have a transition between them (AC6).
/// </summary>
public sealed class FramePlannerProperties
{
    private const int Write = (1 << (int)ResourceState.CopyDestination) | (1 << (int)ResourceState.StorageReadWrite)
        | (1 << (int)ResourceState.ColorTarget) | (1 << (int)ResourceState.DepthReadWrite) | (1 << (int)ResourceState.Present);

    private const int Shader = (1 << (int)ResourceState.UniformRead) | (1 << (int)ResourceState.StorageRead)
        | (1 << (int)ResourceState.StorageReadWrite) | (1 << (int)ResourceState.SampledRead);

    private const ulong Seed = 0x0332_5EED_F4A3_0001;

    // Group 48 reads buffer 2, which group 41 writes in a compute pass.
    private const ulong ReadOfWrittenBuffer = 48;

    // The checker's own resources: texture id -> (mips, layers); view id -> (texture, range); group id -> uses.
    // Textures 8 and 11 are acquired images; 9 and 10 are used at layers or mips 0 and 2 only.
    private static readonly Dictionary<ulong, (int Mips, int Layers)> _textures = new()
    {
        [5] = (1, 1),
        [6] = (2, 1),
        [7] = (2, 2),
        [8] = (1, 1),
        [9] = (1, 3),
        [10] = (3, 1),
        [11] = (1, 1),
    };

    private static readonly Dictionary<ulong, (ulong Texture, SubresourceRange Range)> _views = new()
    {
        [15] = (5, new(0, 1, 0, 1)),
        [16] = (6, new(0, 2, 0, 1)),
        [17] = (7, new(0, 2, 0, 2)),
        [26] = (6, new(1, 1, 0, 1)),
        [27] = (7, new(0, 1, 1, 1)),
        [28] = (8, new(0, 1, 0, 1)),
        [29] = (9, new(0, 1, 0, 1)),
        [30] = (9, new(0, 1, 2, 1)),
        [31] = (10, new(0, 1, 0, 1)),
        [32] = (10, new(2, 1, 0, 1)),
        [33] = (11, new(0, 1, 0, 1)),
    };

    private static readonly Dictionary<ulong, ResourceUse> _groups = new()
    {
        [40] = ResourceUse.Buffer(1, ResourceState.UniformRead, ShaderStages.Vertex),
        [41] = ResourceUse.Buffer(2, ResourceState.StorageReadWrite, ShaderStages.Compute),
        [42] = ResourceUse.Buffer(1, ResourceState.StorageRead, ShaderStages.Fragment | ShaderStages.Compute),
        [43] = ResourceUse.Texture(6, ResourceState.SampledRead, new(0, 2, 0, 1), ShaderStages.Fragment),
        [44] = ResourceUse.Texture(7, ResourceState.StorageReadWrite, new(0, 2, 0, 2), ShaderStages.Compute),
        [45] = ResourceUse.Texture(5, ResourceState.SampledRead, new(0, 1, 0, 1), ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute),
        [46] = ResourceUse.Buffer(3, ResourceState.UniformRead, ShaderStages.Fragment | ShaderStages.Compute),
        [47] = ResourceUse.Texture(7, ResourceState.SampledRead, new(0, 1, 1, 1), ShaderStages.Fragment | ShaderStages.Compute),
        [ReadOfWrittenBuffer] = ResourceUse.Buffer(2, ResourceState.UniformRead, ShaderStages.Fragment | ShaderStages.Compute),
    };

    private static readonly ulong[] _colorViews = [15, 26, 27, 16];
    private static readonly ulong[] _buffers = [1, 2, 3, 90];

    [Fact]
    public void EveryAccessCoveredNoRedundant()
    {
        long checkedUses = 0;
        long checkedTransitions = 0;
        long coveredReads = 0;
        long widenedReads = 0;
        int refusals = 0;
        Gen<int[]> frames = Gen.Int[0, 9999].Array[1, 60];

        // A pinned PCG stream per sample, so every run checks the same frames.
        for (uint stream = 0; stream < 400; stream++)
        {
            int[] steps = frames.Generate(new PCG(stream, Seed), null, out _);
            try
            {
                using var kit = new PlannerKit();
                Register(kit);
                var checker = new Checker();
                var acquired = new List<AcquiredTexture>();
                foreach (int step in steps)
                {
                    if (Record(kit, step, acquired))
                    {
                        refusals += PlanAndCheck(kit, checker, acquired);
                    }
                }

                refusals += PlanAndCheck(kit, checker, acquired);
                checkedUses += checker.Uses;
                checkedTransitions += checker.Transitions;
                coveredReads += checker.CoveredReads;
                widenedReads += checker.WidenedReadsBesideWrites;
            }
            catch (Exception exception)
            {
                // Checker assertions too, so every failure names its stream and steps.
                throw new XunitException($"PCG stream {stream} (seed 0x{Seed:X}) failed: [{string.Join(", ", steps)}]: {exception.Message}", exception);
            }
        }

        // Reach: the runs check thousands of uses and transitions, some frames are refused, and next to a write some reads
        // rely on the planner leaving out a read state to itself whose stages are covered, while others widen the stages.
        Assert.True(checkedUses > 5000, $"only {checkedUses} uses checked");
        Assert.True(checkedTransitions > 2000, $"only {checkedTransitions} transitions checked");
        Assert.True(refusals > 0, "no frame was refused");
        Assert.True(coveredReads > 0, "no read relied on a covered state");
        Assert.True(widenedReads > 0, "no read to itself beside a write widened the stages");
    }

    private static void Register(PlannerKit kit)
    {
        foreach (ulong buffer in _buffers.Where(b => b != 90))
        {
            kit.Planner.States.AddBuffer(buffer);
        }

        foreach ((ulong id, (int mips, int layers)) in _textures)
        {
            kit.Planner.States.AddTexture(id, mips, layers, null);
        }

        foreach ((ulong id, (ulong texture, SubresourceRange range)) in _views)
        {
            kit.Planner.Uses.AddView(id, texture, range);
        }

        foreach ((ulong id, ResourceUse use) in _groups)
        {
            kit.Group(id, use);
        }
    }

    // Records one step; returns true when the step ends the frame.
    private static bool Record(PlannerKit kit, int step, List<AcquiredTexture> acquired)
    {
        int op = step % 9;
        int a = step / 9 % 4;
        int b = step / 36 % 9;
        int c = step / 324 % 4;
        ulong[] groupIds = [.. _groups.Keys];
        switch (op)
        {
            case 0:
                ulong[] groups = c == 0 ? [] : c == 1 ? [groupIds[b]] : [groupIds[b], groupIds[(b + c) % 9]];
                CommandRecords.RenderPass(kit.Commands, [_colorViews[a]], groups: groups, vertex: _buffers[c], index: b % 2 == 0 ? _buffers[(c + 1) % 4] : 0);
                break;
            case 1:
                CommandRecords.ComputePass(kit.Commands, c % 2 == 0 ? [groupIds[b]] : c == 1 ? [groupIds[b], groupIds[(b + 3) % 9]] : [41, ReadOfWrittenBuffer]);
                break;
            case 2:
                CommandRecords.CopyBuffer(kit.Commands, _buffers[a], _buffers[(a + 1 + (b % 3)) % 4]);
                break;
            case 3:
                CommandRecords.CopyToTexture(kit.Commands, _buffers[a], 7, mip: b % 2, layer: c % 2);
                break;
            case 4:
                CommandRecords.CopyTexture(kit.Commands, b % 2 == 0 ? 7UL : 6UL, 7, sourceMip: c % 2, destinationMip: a % 2, sourceLayer: 0, destinationLayer: b / 2 % 2);
                break;
            case 5:
                if (a < 2)
                {
                    CommandRecords.CopyBuffer(kit.Uploads, 90, _buffers[b % 3]);
                }
                else
                {
                    CommandRecords.CopyToTexture(kit.Uploads, 90, a == 2 ? 6UL : 7UL, mip: b % 2, layer: a == 2 ? 0 : c % 2);
                }

                break;
            case 6:
                ulong image = b % 2 == 0 ? 8UL : 11UL;
                if (!acquired.Any(i => i.Texture == image))
                {
                    acquired.Add(new AcquiredTexture(image, Clear: a % 2 == 0));
                    if (a % 2 == 1)
                    {
                        CommandRecords.RenderPass(kit.Commands, [image == 8 ? 28UL : 33UL]);
                    }
                }

                break;
            case 7:
                CommandRecords.RenderPass(kit.Commands, a == 0 ? [29, 30] : a == 1 ? [31, 32] : a == 2 ? [30] : [32], groups: b % 3 == 0 ? [ReadOfWrittenBuffer] : null);
                break;
            default:
                return true;
        }

        return false;
    }

    // Plans the frame; the checker predicts a refusal and otherwise checks the plan. Returns 1 for a refusal.
    private static int PlanAndCheck(PlannerKit kit, Checker checker, List<AcquiredTexture> acquired)
    {
        bool conflict = Checker.HasConflict(kit.Uploads.Written, kit.Commands.Written);
        int refused = 0;
        if (conflict)
        {
            Assert.Throws<InvalidOperationException>(() => kit.Planner.Plan(0, 0, kit.Uploads, kit.Commands, [.. acquired]));
            refused = 1;
            kit.Planner.EndFrame();
        }
        else
        {
            FramePlan plan = kit.Planner.Plan(0, 0, kit.Uploads, kit.Commands, [.. acquired]);
            checker.Check(plan.Commands, acquired);
            kit.Planner.EndFrame();
            checker.EndFrame();
        }

        kit.Uploads.Reset();
        kit.Commands.Reset();
        acquired.Clear();
        return refused;
    }

    /// <summary>The checker's model of every buffer and subresource, carried across frames like the planner's.</summary>
    private sealed class Checker
    {
        private readonly Dictionary<(ulong Id, bool IsTexture, int Mip, int Layer), Unit> _units = [];
        private readonly HashSet<(ulong, bool, int, int)> _pending = [];

        public long Uses { get; private set; }

        public long Transitions { get; private set; }

        public long CoveredReads { get; private set; }

        public long WidenedReadsBesideWrites { get; private set; }

        public static bool HasConflict(ReadOnlySpan<byte> uploads, ReadOnlySpan<byte> commands)
        {
            foreach (List<ResourceUse> work in Work(uploads).Concat(Work(commands)))
            {
                foreach (IGrouping<(ulong, bool, int, int), ((ulong, bool, int, int) Key, ResourceUse Use)> unit in work.Where(u => u.IsTexture).SelectMany(Expand).GroupBy(x => x.Key))
                {
                    if (unit.Select(x => x.Use.State).Distinct().Count() > 1)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public void Check(ReadOnlySpan<byte> plan, List<AcquiredTexture> acquired)
        {
            foreach (AcquiredTexture image in acquired)
            {
                _units[(image.Texture, true, 0, 0)] = new Unit();
            }

            var reader = new CommandReader(plan);
            byte[] bytes = plan.ToArray();
            int offset = 0;
            bool afterBarrier = false;
            while (reader.MoveNext())
            {
                int size = UsageDerivation.RecordSize(bytes, offset);
                if (reader.Kind == CommandKind.Barrier)
                {
                    Barrier(reader.Trailing<ResourceTransition>());
                    afterBarrier = true;
                    offset += size;
                    continue;
                }

                bool pass = reader.Kind is CommandKind.BeginRenderPass or CommandKind.BeginComputePass;
                List<ResourceUse> uses = reader.Kind == CommandKind.ClearSwapchainImage
                    ? [ResourceUse.Texture(acquired[reader.Payload<ClearSwapchainImageCommand>().AcquiredIndex].Texture, ResourceState.ColorTarget, SubresourceRange.Single(0, 0))]
                    : Work(bytes.AsSpan(offset)).First();
                Access(uses);
                if (afterBarrier && (pass || reader.Kind == CommandKind.ClearSwapchainImage))
                {
                    // Every unit a barrier transitioned is used before the next pass or clear is done: no transition
                    // is for nothing.
                    Assert.Empty(_pending);
                }

                while (pass && reader.Kind is not (CommandKind.EndRenderPass or CommandKind.EndComputePass))
                {
                    offset += size;
                    Assert.True(reader.MoveNext());
                    size = UsageDerivation.RecordSize(bytes, offset);
                }

                afterBarrier = false;
                offset += size;
            }

            _pending.RemoveWhere(k => _units[k].States == 1 << (int)ResourceState.Present);
            Assert.Empty(_pending);
            foreach (AcquiredTexture image in acquired)
            {
                Assert.Equal(1 << (int)ResourceState.Present, _units[(image.Texture, true, 0, 0)].States);
            }
        }

        public void EndFrame()
        {
            foreach ((ulong Id, bool IsTexture, int Mip, int Layer) key in _units.Keys.Where(k => !k.IsTexture && k.Id == 90).ToList())
            {
                _ = _units.Remove(key);
            }
        }

        private static IEnumerable<((ulong, bool, int, int) Key, ResourceUse Use)> Expand(ResourceUse use)
        {
            if (!use.IsTexture)
            {
                yield return ((use.Resource, false, 0, 0), use);
                yield break;
            }

            for (int mip = use.Range.BaseMipLevel; mip < use.Range.BaseMipLevel + use.Range.MipLevelCount; mip++)
            {
                for (int layer = use.Range.BaseArrayLayer; layer < use.Range.BaseArrayLayer + use.Range.ArrayLayerCount; layer++)
                {
                    yield return ((use.Resource, true, mip, layer), use);
                }
            }
        }

        private static IEnumerable<((ulong, bool, int, int) Key, ResourceTransition Transition)> Expand(ResourceTransition t)
        {
            for (int mip = t.BaseMipLevel; mip < t.BaseMipLevel + Math.Max(1, t.MipLevelCount); mip++)
            {
                for (int layer = t.BaseArrayLayer; layer < t.BaseArrayLayer + Math.Max(1, t.ArrayLayerCount); layer++)
                {
                    yield return ((t.Resource, t.IsTexture, mip, layer), t);
                }
            }
        }

        // The uses of each unit of work in a stream, decoded with the checker's own tables: a pass, or one record.
        private static List<List<ResourceUse>> Work(ReadOnlySpan<byte> stream)
        {
            var units = new List<List<ResourceUse>>();
            var reader = new CommandReader(stream);
            List<ResourceUse>? pass = null;
            ShaderStages stages = ShaderStages.None;
            while (reader.MoveNext())
            {
                List<ResourceUse> uses = pass ?? [];
                switch (reader.Kind)
                {
                    case CommandKind.Barrier:
                        continue;
                    case CommandKind.BeginRenderPass:
                        (pass, stages) = ([], ShaderStages.Vertex | ShaderStages.Fragment);
                        foreach (AttachmentCommand attachment in reader.Trailing<AttachmentCommand>())
                        {
                            (ulong texture, SubresourceRange range) = _views[attachment.View];
                            pass.Add(ResourceUse.Texture(texture, ResourceState.ColorTarget, range));
                        }

                        continue;
                    case CommandKind.BeginComputePass:
                        (pass, stages) = ([], ShaderStages.Compute);
                        continue;
                    case CommandKind.EndRenderPass or CommandKind.EndComputePass:
                        units.Add(uses);
                        pass = null;
                        continue;
                    case CommandKind.SetBindGroup:
                        ResourceUse use = _groups[reader.Payload<SetBindGroupCommand>().BindGroup];
                        if ((use.Stages & stages) != 0)
                        {
                            uses.Add(use with { Stages = use.Stages & stages });
                        }

                        break;
                    case CommandKind.SetVertexBuffer:
                        uses.Add(ResourceUse.Buffer(reader.Payload<SetVertexBufferCommand>().Buffer, ResourceState.VertexBuffer));
                        break;
                    case CommandKind.SetIndexBuffer:
                        uses.Add(ResourceUse.Buffer(reader.Payload<SetIndexBufferCommand>().Buffer, ResourceState.IndexBuffer));
                        break;
                    case CommandKind.CopyBufferToBuffer:
                        uses.Add(ResourceUse.Buffer(reader.Payload<CopyBufferToBufferCommand>().Source, ResourceState.CopySource));
                        uses.Add(ResourceUse.Buffer(reader.Payload<CopyBufferToBufferCommand>().Destination, ResourceState.CopyDestination));
                        break;
                    case CommandKind.CopyBufferToTexture:
                        CopyBufferTextureCommand copy = reader.Payload<CopyBufferTextureCommand>();
                        uses.Add(ResourceUse.Buffer(copy.Buffer, ResourceState.CopySource));
                        uses.Add(ResourceUse.Texture(copy.Texture, ResourceState.CopyDestination, SubresourceRange.Single(copy.MipLevel, copy.ArrayLayer)));
                        break;
                    case CommandKind.CopyTextureToTexture:
                        CopyTextureToTextureCommand textures = reader.Payload<CopyTextureToTextureCommand>();
                        uses.Add(ResourceUse.Texture(textures.Source, ResourceState.CopySource, SubresourceRange.Single(textures.SourceMipLevel, textures.SourceArrayLayer)));
                        uses.Add(ResourceUse.Texture(textures.Destination, ResourceState.CopyDestination, SubresourceRange.Single(textures.DestinationMipLevel, textures.DestinationArrayLayer)));
                        break;
                }

                if (pass is null)
                {
                    units.Add(uses);
                }
            }

            return units;
        }

        private void Barrier(ReadOnlySpan<ResourceTransition> transitions)
        {
            foreach (IGrouping<(ulong, bool, int, int), ((ulong, bool, int, int) Key, ResourceTransition Transition)> group in transitions.ToArray().SelectMany(Expand).GroupBy(x => x.Key))
            {
                Assert.False(_pending.Contains(group.Key), $"second transition of {group.Key} with no access since the first");
                Unit unit = _units.GetValueOrDefault(group.Key) ?? new Unit();
                var seen = new HashSet<(ResourceState, ResourceState)>();
                bool merge = true;
                int afters = 0;
                int readsToThemselves = 0;
                ShaderStages afterStages = ShaderStages.None;
                foreach (ResourceTransition t in group.Select(x => x.Transition))
                {
                    Transitions++;
                    Assert.True(seen.Add((t.Before, t.After)), $"duplicate transition {TransitionText.Text(t)}");
                    Assert.True(unit.States == 0 ? t.Before == ResourceState.Undefined : (unit.States & (1 << (int)t.Before)) != 0, $"{TransitionText.Text(t)} doesn't start from the unit's state {unit.States}");
                    Assert.Equal(IsShader(t.Before) ? unit.Stages : ShaderStages.None, t.BeforeStages);
                    bool readToRead = ((1 << (int)t.Before | 1 << (int)t.After) & Write) == 0 && t.Before != ResourceState.Undefined;
                    Assert.False(t.Before == t.After && readToRead && (t.AfterStages & ~unit.Stages) == 0, $"redundant {TransitionText.Text(t)}");
                    merge &= readToRead && (!t.IsTexture || t.Before == t.After);
                    readsToThemselves += t.Before == t.After && readToRead ? 1 : 0;
                    afters |= 1 << (int)t.After;
                    afterStages |= t.AfterStages;
                }

                // Next to a write, the planner leaves out a read state to itself whose stages are already covered: when no
                // transition widens the stages, the unit's current read states stay usable by the next access.
                int covered = (afterStages & ~unit.Stages) == 0 ? unit.States & ~Write : 0;
                WidenedReadsBesideWrites += merge ? 0 : readsToThemselves;
                _units[group.Key] = merge
                    ? unit with { States = unit.States | afters, Stages = unit.Stages | afterStages, TransitionedSinceAccess = true, Covered = 0 }
                    : unit with { States = afters, Stages = afterStages, TransitionedSinceAccess = true, Covered = covered };
                _ = _pending.Add(group.Key);
            }
        }

        private void Access(List<ResourceUse> uses)
        {
            foreach (IGrouping<(ulong, bool, int, int), ((ulong, bool, int, int) Key, ResourceUse Use)> group in uses.SelectMany(Expand).GroupBy(x => x.Key))
            {
                Unit unit = _units.GetValueOrDefault(group.Key) ?? new Unit();
                bool write = false;
                int used = 0;
                foreach (ResourceUse use in group.Select(x => x.Use))
                {
                    Uses++;
                    Assert.True(((unit.States | unit.Covered) & (1 << (int)use.State)) != 0, $"{TransitionText.Text(use)} isn't covered by the unit's states {unit.States}");
                    Assert.Equal(ShaderStages.None, use.Stages & ~unit.Stages);
                    CoveredReads += (unit.States & (1 << (int)use.State)) == 0 ? 1 : 0;
                    write |= ((1 << (int)use.State) & Write) != 0;
                    used |= 1 << (int)use.State;
                }

                Assert.False(unit.Accessed && (write || unit.LastWrite) && !unit.TransitionedSinceAccess, $"hazard on {group.Key} without a transition");
                _units[group.Key] = unit with { States = unit.States | used, Accessed = true, LastWrite = write, TransitionedSinceAccess = false, Covered = 0 };
                _ = _pending.Remove(group.Key);
            }
        }

        private static bool IsShader(ResourceState state) => ((1 << (int)state) & Shader) != 0;
    }

    private sealed record Unit
    {
        public int States { get; init; }

        public ShaderStages Stages { get; init; }

        public bool Accessed { get; init; }

        public bool LastWrite { get; init; }

        public bool TransitionedSinceAccess { get; init; }

        // Read states a write's barrier left out because they were covered; usable by the next access only.
        public int Covered { get; init; }
    }
}
