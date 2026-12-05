using System;
using System.Globalization;
using System.Text;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Storage;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Queries;
using BrutalEngine.World.Tests.Systems;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary>Worlds, snapshots, ticks and single-system schedules for the hierarchy tests.</summary>
internal static class HierarchyTestSupport
{
    /// <summary>A world over <paramref name="allocator"/> with the smallest chunks and the given depth limit.</summary>
    public static EcsWorld NewWorld(INativeAllocator allocator, int maxHierarchyDepth = 64) =>
        new(new WorldOptions
        {
            Allocator = allocator,
            ChunkBytes = WorldOptions.SmallestChunkBytes,
            InitialEntityCapacity = 16,
            MaxHierarchyDepth = maxHierarchyDepth,
        });

    /// <summary>Spawns <paramref name="count"/> entities, each with a <see cref="Health"/> of its index.</summary>
    public static Entity[] SpawnMany(EcsWorld world, int count)
    {
        var entities = new Entity[count];
        for (int i = 0; i < count; i++)
        {
            entities[i] = world.Spawn(new Health(i));
        }

        return entities;
    }

    /// <summary>
    /// Describes the hierarchy and storage state of <paramref name="entities"/>: each one's parent, children and
    /// location, plus the registry size and archetype count. Equal text means nothing changed.
    /// </summary>
    public static string Snapshot(EcsWorld world, params Entity[] entities)
    {
        StringBuilder text = new();
        text.Append(CultureInfo.InvariantCulture, $"types={world.Components.Count} archetypes={world.ArchetypeCount};");
        foreach (Entity entity in entities)
        {
            EntityRecord record = world.Entities.Validate(entity);
            string parent = world.TryGet(entity, out Parent p) ? p.Value.ToString() : "-";
            text.Append(CultureInfo.InvariantCulture, $" {entity}: parent={parent} children=[{string.Join(",", world.GetChildren(entity).ToArray())}]");
            text.Append(CultureInfo.InvariantCulture, $" at=({record.Archetype},{record.Chunk},{record.Row}) health={world.Get<Health>(entity).Value};");
        }

        return text.ToString();
    }

    /// <summary>The <c>Added</c> tick (<paramref name="added"/>) or <c>Changed</c> tick of <typeparamref name="T"/> in the entity's chunk.</summary>
    public static uint Tick<T>(EcsWorld world, Entity entity, bool added)
        where T : unmanaged, IComponent
    {
        EntityRecord record = world.Entities.Validate(entity);
        Archetype archetype = world.Archetypes[record.Archetype];
        ChunkTable chunks = archetype.Chunks;
        return (added ? chunks.GetAdded(record.Chunk) : chunks.GetChanged(record.Chunk))[EnumerationSupport.ColumnOf<T>(world, archetype)];
    }

    /// <summary>
    /// Runs <paramref name="action"/> once inside a system named <c>S</c> configured by <paramref name="configure"/>,
    /// and returns what it threw, or <see langword="null"/>.
    /// </summary>
    public static Exception? RunInSystem(EcsWorld world, Action<SystemBuilder> configure, Action<EcsWorld> action)
    {
        Exception? failure = null;
        Schedule schedule = new(world, ScheduleLabel.Update);
        schedule.Add(
            new TestSystem(configure, (in SystemContext context) =>
            {
                try
                {
                    action(context.World);
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            }),
            ScheduleOrderingTests.Options("S"));
        schedule.Run(TimeSpan.Zero);
        return failure;
    }

    /// <summary>The <see cref="IComponent.Info"/> of <typeparamref name="T"/>, which engine components implement explicitly.</summary>
    public static ComponentInfo InfoOf<T>()
        where T : IComponent => T.Info;
}
