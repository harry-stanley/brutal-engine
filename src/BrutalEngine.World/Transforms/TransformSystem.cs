using System;
using System.Numerics;
using BrutalEngine.World.Hierarchy;

namespace BrutalEngine.World.Transforms;

/// <summary>
/// The system that writes <see cref="WorldTransform2D"/> from <see cref="LocalTransform2D"/> through the hierarchy
/// (docs/design/world.md, section 8, "2D transforms"). Every world installs one in <see cref="ScheduleLabel.PostUpdate"/>
/// under <see cref="SystemName"/>, pinned last behind <see cref="Schedule.TransformSyncPointName"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Each run.</b> First the roots, the entities with both transform components and no <see cref="Parent"/>, chunk by
/// chunk: each gets <c>World = Local.ToMatrix()</c>, except in chunks whose <see cref="LocalTransform2D"/>
/// <c>Changed</c> and <c>Added</c> ticks are both no newer than the system's last run, which are skipped (every chunk
/// is written on the first run). Then, for every entity with <see cref="Children"/> and no <see cref="Parent"/>, a
/// depth-first walk in children order gives each descendant with both components
/// <c>World = Local.ToMatrix() * parentMatrix</c>, every run. <c>parentMatrix</c> is the parent's world matrix when the
/// parent has both components, and the identity otherwise. An entity missing either component gets nothing written;
/// the walk continues through it. The system never adds or removes components.
/// </para>
/// <para>
/// <b>Access.</b> It reads <see cref="LocalTransform2D"/> and <see cref="Children"/>, writes
/// <see cref="WorldTransform2D"/>, and filters on <see cref="Parent"/>. Games may add more instances to other schedules
/// (one object per entry); those follow the ordinary ordering rules.
/// </para>
/// <para>
/// <b>Allocation and threading.</b> <see cref="Configure"/> allocates (setup work). <see cref="Run"/> allocates no
/// managed memory, except to grow its walk stack the first time the hierarchy is deeper than any run before. The
/// schedule calls both on the world's owner thread.
/// </para>
/// </remarks>
public sealed class TransformSystem : ISystem
{
    /// <summary>The name of the world's instance in its schedule (docs/design/world.md, section 8): <c>"TransformSystem"</c>.</summary>
    public const string SystemName = "TransformSystem";

    // The roots: Read<LocalTransform2D>, Write<WorldTransform2D>, Without<Parent>.
    private Query? _roots;

    // The walk starts: With<Children>, Without<Parent>.
    private Query? _tops;

    // The walk stack: one frame per level being walked; grows only past the deepest walk so far.
    private Frame[] _frames = [];

    /// <summary>The number of root chunks the last run wrote; read by tests.</summary>
    internal int LastRunWrittenChunks { get; private set; }

    /// <summary>The number of root chunks the last run skipped as unchanged; read by tests.</summary>
    internal int LastRunSkippedChunks { get; private set; }

    /// <summary>Declares the system's two queries and its access to <see cref="Children"/>.</summary>
    /// <param name="builder">The builder the schedule passes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <remarks>Called by <see cref="Schedule.Build"/>. Allocates the queries.</remarks>
    public void Configure(SystemBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _roots = builder.Query().Read<LocalTransform2D>().Write<WorldTransform2D>().Without<Parent>().Build();
        _tops = builder.Query().With<Children>().Without<Parent>().Build();
        _ = builder.Reads<Children>();
    }

    /// <summary>Propagates the transforms once (see the type's remarks, "Each run").</summary>
    /// <param name="context">The run's context, from the schedule.</param>
    /// <exception cref="InvalidOperationException"><see cref="Configure"/> hasn't run.</exception>
    /// <remarks>Allocates nothing, except to grow the walk stack (see the type's remarks).</remarks>
    public void Run(in SystemContext context)
    {
        if (_roots is null || _tops is null)
        {
            throw new InvalidOperationException("TransformSystem.Run: the system isn't configured; add it to a schedule, which configures it.");
        }

        WriteRoots(_roots);
        EcsWorld world = context.World;
        foreach (ChunkView chunk in _tops)
        {
            foreach (Entity top in chunk.Entities)
            {
                Walk(world, top);
            }
        }
    }

    // The entity's world matrix if it has both components, otherwise the identity its children use.
    private static Matrix3x2 OwnMatrix(EcsWorld world, Entity entity) =>
        world.TryGet(entity, out WorldTransform2D own) && world.Has<LocalTransform2D>(entity) ? own.Matrix : Matrix3x2.Identity;

    // Writes the entity's world matrix from its parent's when it has both components; returns what its children use.
    private static Matrix3x2 Propagate(EcsWorld world, Entity entity, in Matrix3x2 parentMatrix)
    {
        if (!world.TryGet(entity, out LocalTransform2D local) || !world.Has<WorldTransform2D>(entity))
        {
            return Matrix3x2.Identity;
        }

        Matrix3x2 matrix = local.ToMatrix() * parentMatrix;
        world.Write<WorldTransform2D>(entity).Matrix = matrix;
        return matrix;
    }

    private void WriteRoots(Query roots)
    {
        int written = 0;
        int skipped = 0;
        foreach (ChunkView chunk in roots)
        {
            if (!chunk.Changed<LocalTransform2D>() && !chunk.Added<LocalTransform2D>())
            {
                skipped++;
                continue;
            }

            written++;
            ReadOnlySpan<LocalTransform2D> locals = chunk.Read<LocalTransform2D>();
            Span<WorldTransform2D> worlds = chunk.Write<WorldTransform2D>();
            for (int row = 0; row < locals.Length; row++)
            {
                worlds[row].Matrix = locals[row].ToMatrix();
            }
        }

        LastRunWrittenChunks = written;
        LastRunSkippedChunks = skipped;
    }

    // Pre-order: a child is written before its own children read its matrix. The frames hold children lists' slab
    // ranges, which stay put: the walk makes no structural change.
    private void Walk(EcsWorld world, Entity top)
    {
        if (!world.TryGetLocationWithChildren(top, out _, out Children list))
        {
            return;
        }

        int depth = Push(0, list, OwnMatrix(world, top));
        while (depth > 0)
        {
            ref Frame frame = ref _frames[depth - 1];
            if (frame.Next == frame.Count)
            {
                depth--;
                continue;
            }

            Entity child = world.ChildrenSlab.Range(frame.Start, frame.Count)[frame.Next++];
            Matrix3x2 matrix = Propagate(world, child, frame.ParentMatrix);
            if (world.TryGetLocationWithChildren(child, out _, out Children grandchildren))
            {
                depth = Push(depth, grandchildren, matrix);
            }
        }
    }

    private int Push(int depth, Children list, in Matrix3x2 parentMatrix)
    {
        if (depth == _frames.Length)
        {
            Array.Resize(ref _frames, Math.Max(8, 2 * _frames.Length));
        }

        _frames[depth] = new Frame(list.Start, list.Count, parentMatrix);
        return depth + 1;
    }

    /// <summary>One level of the walk: a children list's slab range, the next entry, and the list owner's matrix.</summary>
    private struct Frame(int start, int count, Matrix3x2 parentMatrix)
    {
        public readonly int Start = start;
        public readonly int Count = count;
        public readonly Matrix3x2 ParentMatrix = parentMatrix;
        public int Next;
    }
}
