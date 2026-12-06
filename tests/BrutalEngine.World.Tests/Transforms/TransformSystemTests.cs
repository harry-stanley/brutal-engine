using System;
using System.Numerics;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Hierarchy;
using BrutalEngine.World.Tests.Queries;
using BrutalEngine.World.Tests.Systems;
using BrutalEngine.World.Transforms;
using Xunit;

namespace BrutalEngine.World.Tests.Transforms;

/// <summary>
/// <see cref="TransformSystem"/>: what it writes, which root chunks it skips and what its steady runs allocate, run in a
/// schedule of its own (docs/design/world.md, section 8, "Propagation").
/// </summary>
public sealed partial class TransformSystemTests
{
    // A world matrix no transform produces here: entities the system must not write keep it.
    internal static readonly Matrix3x2 Sentinel = new(9f, 8f, 7f, 6f, 5f, 4f);

    [Fact]
    public void Roots_Descendants_IdentityRule()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            // Every local differs, with rotation and non-uniform scale, so no product commutes or equals another's.
            LocalTransform2D a = Local(10f, 0f, 0.5f, 2f, 1f);
            LocalTransform2D b = Local(0f, 5f, -1f, 1f, 3f);
            LocalTransform2D c = Local(1f, 1f, 2f, 0.5f, 2f);
            LocalTransform2D d = Local(-4f, 2f, 0.25f, 3f, 1.5f);
            LocalTransform2D e = Local(7f, -3f, 1f, 1f, 2f);
            LocalTransform2D f = Local(2f, 9f, -0.5f, 2f, 0.5f);
            LocalTransform2D g = Local(3f, 3f, 1.5f, 1f, 4f);
            LocalTransform2D h = Local(-6f, 1f, -2f, 0.25f, 1f);
            LocalTransform2D i = Local(5f, 5f, 0.75f, 2f, 3f);

            Entity root = world.Spawn(a, World(Sentinel));
            Entity child = SpawnChild(world, root, b);
            Entity sibling = SpawnChild(world, root, e);
            Entity grandchild = SpawnChild(world, child, c);

            // Parents without both components: their children use the identity, and the walk continues through them.
            Entity group = world.Spawn(new Health(1));
            Entity underGroup = SpawnChild(world, group, d);
            Entity localOnly = world.Spawn(f);
            world.SetParent(localOnly, root);
            Entity underLocalOnly = SpawnChild(world, localOnly, g);
            Entity worldOnly = world.Spawn(World(Sentinel));
            world.SetParent(worldOnly, root);
            Entity underWorldOnly = SpawnChild(world, worldOnly, h);
            Entity worldOnlyRoot = world.Spawn(World(Sentinel));
            Entity underWorldOnlyRoot = SpawnChild(world, worldOnlyRoot, i);
            Entity localOnlyRoot = world.Spawn(a);
            int archetypes = world.ArchetypeCount;
            _ = Install(world, out Schedule schedule);

            schedule.Run(TimeSpan.Zero);

            Matrix3x2 rootMatrix = a.ToMatrix();
            Matrix3x2 childMatrix = b.ToMatrix() * rootMatrix;
            Assert.Equal(rootMatrix, WorldOf(world, root));
            Assert.Equal(childMatrix, WorldOf(world, child));
            Assert.Equal(e.ToMatrix() * rootMatrix, WorldOf(world, sibling));
            Assert.Equal(c.ToMatrix() * childMatrix, WorldOf(world, grandchild));
            Assert.Equal(d.ToMatrix(), WorldOf(world, underGroup));
            Assert.Equal(g.ToMatrix(), WorldOf(world, underLocalOnly));
            Assert.Equal(h.ToMatrix(), WorldOf(world, underWorldOnly));
            Assert.Equal(i.ToMatrix(), WorldOf(world, underWorldOnlyRoot));

            // Missing a component: nothing written, nothing added.
            Assert.Equal(Sentinel, WorldOf(world, worldOnly));
            Assert.Equal(Sentinel, WorldOf(world, worldOnlyRoot));
            Assert.False(world.Has<WorldTransform2D>(localOnly));
            Assert.False(world.Has<WorldTransform2D>(localOnlyRoot));
            Assert.False(world.Has<LocalTransform2D>(group));
            Assert.Equal(archetypes, world.ArchetypeCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void UnchangedRootChunks_Skipped()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            // Three or more chunks of roots, the last one not full.
            Entity first = world.Spawn(Local(0f, 0f, 0f, 1f, 1f), World(Sentinel));
            Archetype archetype = EnumerationSupport.ArchetypeOf(world, first);
            int perChunk = archetype.Layout.Capacity;
            var roots = new Entity[(2 * perChunk) + (perChunk / 2) + 1];
            roots[0] = first;
            for (int n = 1; n < roots.Length; n++)
            {
                roots[n] = world.Spawn(Local(n, 0f, 0.1f * n, 1f, 2f), World(Sentinel));
            }

            int chunks = archetype.Chunks.ChunkCount;
            Assert.Equal(3, chunks);
            TransformSystem system = Install(world, out Schedule schedule);

            // The first run writes every chunk.
            Run(schedule, world);
            Assert.Equal((chunks, 0), (system.LastRunWrittenChunks, system.LastRunSkippedChunks));
            Assert.All(roots, root => Assert.Equal(world.Get<LocalTransform2D>(root).ToMatrix(), WorldOf(world, root)));

            // Nothing changed: every chunk is skipped, so world matrices overwritten since keep their values.
            Entity[] probes = [roots[0], roots[perChunk], roots[^1]];
            foreach (Entity probe in probes)
            {
                world.Write<WorldTransform2D>(probe).Matrix = Sentinel;
            }

            Run(schedule, world);
            Assert.Equal((0, chunks), (system.LastRunWrittenChunks, system.LastRunSkippedChunks));
            Assert.All(probes, probe => Assert.Equal(Sentinel, WorldOf(world, probe)));

            // Changed only (a write): that chunk alone is written, all of its rows.
            world.AdvanceChangeTick();
            world.Write<LocalTransform2D>(roots[perChunk + 1]).Position = new Vector2(-50f, 25f);
            Run(schedule, world);
            Assert.Equal((1, chunks - 1), (system.LastRunWrittenChunks, system.LastRunSkippedChunks));
            Assert.Equal(world.Get<LocalTransform2D>(roots[perChunk + 1]).ToMatrix(), WorldOf(world, roots[perChunk + 1]));
            Assert.Equal(world.Get<LocalTransform2D>(roots[perChunk]).ToMatrix(), WorldOf(world, roots[perChunk]));
            Assert.Equal(Sentinel, WorldOf(world, roots[0]));
            Assert.Equal(Sentinel, WorldOf(world, roots[^1]));

            // Added only: a spawn into the last chunk stamps both ticks; put Changed back, so only Added is newer.
            uint changed = HierarchyTestSupport.Tick<LocalTransform2D>(world, roots[^1], added: false);
            world.AdvanceChangeTick();
            Entity added = world.Spawn(Local(4f, 4f, 1f, 3f, 1f), World(Sentinel));
            Assert.Equal(EnumerationSupport.ChunkOf(world, roots[^1]), EnumerationSupport.ChunkOf(world, added));
            SetChangedTick(world, added, changed);
            Assert.True(HierarchyTestSupport.Tick<LocalTransform2D>(world, added, added: true) > changed);
            Run(schedule, world);
            Assert.Equal((1, chunks - 1), (system.LastRunWrittenChunks, system.LastRunSkippedChunks));
            Assert.Equal(world.Get<LocalTransform2D>(added).ToMatrix(), WorldOf(world, added));
            Assert.Equal(world.Get<LocalTransform2D>(roots[^1]).ToMatrix(), WorldOf(world, roots[^1]));
            Assert.Equal(Sentinel, WorldOf(world, roots[0]));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void DeepChain_EveryLevelWritten_SecondRunDoesNotAllocate()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            // A chain at the default depth limit, 64 levels below its root: far past the walk stack's first 8 frames.
            var chain = new Entity[65];
            var locals = new LocalTransform2D[chain.Length];
            for (int level = 0; level < chain.Length; level++)
            {
                locals[level] = Local(level % 5, 1f - (level % 3), 0.1f + (0.05f * level), 1f + (0.01f * (level % 4)), 1f - (0.01f * (level % 3)));
                chain[level] = level == 0 ? world.Spawn(locals[0], World(Sentinel)) : SpawnChild(world, chain[level - 1], locals[level]);
            }

            _ = Install(world, out Schedule schedule);

            // The first run grows the walk stack; the second walks through the grown stack and allocates nothing.
            Run(schedule, world);
            AssertChain(world, chain, locals);
            long before = GC.GetAllocatedBytesForCurrentThread();
            schedule.Run(TimeSpan.Zero);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, allocated);
            AssertChain(world, chain, locals);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void TwoWalkStartsInOneChunk_BothWalked()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            LocalTransform2D a = Local(4f, -1f, 0.5f, 2f, 1f);
            LocalTransform2D b = Local(-3f, 2f, 1f, 1f, 3f);
            LocalTransform2D c = Local(1f, 6f, -0.75f, 0.5f, 2f);
            LocalTransform2D d = Local(2f, 2f, 1.25f, 3f, 1f);
            Entity first = world.Spawn(a, World(Sentinel));
            Entity second = world.Spawn(b, World(Sentinel));
            Entity firstChild = SpawnChild(world, first, c);
            Entity secondChild = SpawnChild(world, second, d);
            Assert.Equal(EnumerationSupport.ArchetypeOf(world, first), EnumerationSupport.ArchetypeOf(world, second));
            Assert.Equal(EnumerationSupport.ChunkOf(world, first), EnumerationSupport.ChunkOf(world, second));
            _ = Install(world, out Schedule schedule);

            schedule.Run(TimeSpan.Zero);

            Assert.Equal(c.ToMatrix() * a.ToMatrix(), WorldOf(world, firstChild));
            Assert.Equal(d.ToMatrix() * b.ToMatrix(), WorldOf(world, secondChild));
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Run_Unconfigured_Throws()
    {
        TransformSystem system = new();

        InvalidOperationException run = Assert.Throws<InvalidOperationException>(() => system.Run(default));
        ArgumentNullException configure = Assert.Throws<ArgumentNullException>(() => system.Configure(null!));

        Assert.Contains("TransformSystem.Run: the system isn't configured", run.Message, StringComparison.Ordinal);
        Assert.Equal("builder", configure.ParamName);
    }

    [Fact]
    public void Steady_DoesNotAllocate()
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = EntityTestSupport.NewWorld(tracking, initialEntityCapacity: 32 * 1024))
        {
            for (int n = 0; n < 10_000; n++)
            {
                _ = world.Spawn(Local(n, -n, 0.001f * n, 1f, 1f), World(default));
            }

            // A 10,000-node hierarchy, four levels: 1 + 9 + 90 + 9,900.
            Entity top = world.Spawn(Local(1f, 2f, 0.5f, 2f, 2f), World(default));
            Entity leaf = Entity.Null;
            for (int x = 0; x < 9; x++)
            {
                Entity level1 = SpawnChild(world, top, Local(x, 1f, 0.1f, 1f, 1f));
                for (int y = 0; y < 10; y++)
                {
                    Entity level2 = SpawnChild(world, level1, Local(y, 2f, 0.2f, 1f, 1f));
                    for (int z = 0; z < 110; z++)
                    {
                        leaf = SpawnChild(world, level2, Local(z, 3f, 0.3f, 1f, 1f));
                    }
                }
            }

            using Query touch = world.Query().Write<LocalTransform2D>().Without<Parent>().Build();
            TransformSystem system = Install(world, out Schedule schedule);

            // Warm up both root paths (written and skipped), the walk stack and every JIT path.
            Frame(schedule, world, touch);
            Run(schedule, world);
            Frame(schedule, world, touch);

            long before = GC.GetAllocatedBytesForCurrentThread();
            Frame(schedule, world, touch);
            int written = system.LastRunWrittenChunks;
            schedule.Run(TimeSpan.Zero);
            int skipped = system.LastRunSkippedChunks;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, allocated);
            Assert.True(written > 1, $"written {written}");
            Assert.True(skipped > 1, $"skipped {skipped}");
            Entity level2Parent = world.Get<Parent>(leaf).Value;
            Assert.Equal(world.Get<LocalTransform2D>(leaf).ToMatrix() * WorldOf(world, level2Parent), WorldOf(world, leaf));
        }

        tracking.ThrowIfLeaks();
    }

    internal static LocalTransform2D Local(float x, float y, float rotation, float scaleX, float scaleY) =>
        new() { Position = new Vector2(x, y), Rotation = rotation, Scale = new Vector2(scaleX, scaleY) };

    internal static WorldTransform2D World(Matrix3x2 matrix) => new() { Matrix = matrix };

    internal static Matrix3x2 WorldOf(EcsWorld world, Entity entity) => world.Get<WorldTransform2D>(entity).Matrix;

    internal static Entity SpawnChild(EcsWorld world, Entity parent, LocalTransform2D local)
    {
        Entity child = world.Spawn(local, World(Sentinel));
        world.SetParent(child, parent);
        return child;
    }

    internal static SystemOptions Options(string name) => new() { Name = name };

    // Each level's world matrix is its local's matrix times the level above's.
    private static void AssertChain(EcsWorld world, Entity[] chain, LocalTransform2D[] locals)
    {
        Matrix3x2 parent = Matrix3x2.Identity;
        for (int level = 0; level < chain.Length; level++)
        {
            parent = level == 0 ? locals[0].ToMatrix() : locals[level].ToMatrix() * parent;
            Assert.Equal(parent, WorldOf(world, chain[level]));
        }
    }

    // The system alone in a schedule of its own, as a game may add one.
    internal static TransformSystem Install(EcsWorld world, out Schedule schedule)
    {
        TransformSystem system = new();
        schedule = new Schedule(world, new ScheduleLabel("Transforms"));
        schedule.Add(system, Options(TransformSystem.SystemName));
        return system;
    }

    // Runs the schedule, then advances the change tick, so writes after it are newer than the system's last run.
    private static void Run(Schedule schedule, EcsWorld world)
    {
        schedule.Run(TimeSpan.Zero);
        world.AdvanceChangeTick();
    }

    // Stamps every root chunk's LocalTransform2D as changed, then runs the schedule.
    private static void Frame(Schedule schedule, EcsWorld world, Query touch)
    {
        foreach (ChunkView chunk in touch)
        {
            _ = chunk.Write<LocalTransform2D>();
        }

        Run(schedule, world);
    }

    private static void SetChangedTick(EcsWorld world, Entity entity, uint tick)
    {
        Archetype archetype = EnumerationSupport.ArchetypeOf(world, entity);
        archetype.Chunks.GetChanged(EnumerationSupport.ChunkOf(world, entity))[EnumerationSupport.ColumnOf<LocalTransform2D>(world, archetype)] = tick;
    }
}
