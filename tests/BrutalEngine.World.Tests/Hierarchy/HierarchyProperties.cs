using System;
using System.Collections.Generic;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Tests.Entities;
using CsCheck;
using Xunit;

namespace BrutalEngine.World.Tests.Hierarchy;

/// <summary>
/// Random <see cref="EcsWorld.SetParent"/> and <see cref="EcsWorld.ClearParent"/> sequences against a reference tree
/// that shares no code with the world: a parent map and child lists, with its own recursive depth and descendant rules.
/// </summary>
public sealed class HierarchyProperties
{
    private const int Entities = 16;
    private const int Steps = 1500;

    /// <summary>
    /// Five samples of 1,500 steps over 16 entities, with a depth limit from 1 to 5 so every rule is reached, generated
    /// from a pinned PCG stream and seed so every run checks the same samples and a failure reproduces. After each
    /// step the world agrees with the model on every entity's parent, children (in order) and <see cref="Children"/>
    /// component; each refused call threw <see cref="InvalidOperationException"/> for the reason the model gives and
    /// changed nothing; and each sample leaves no native block behind.
    /// </summary>
    [Fact]
    public void MatchesReferenceTree()
    {
        int[] totals = new int[4];
        var gen = Gen.Select(Gen.Int[1, 5], Gen.Int[0, 99].Array[Steps], Gen.Int[0, Entities - 1].Array[Steps], Gen.Int[0, Entities - 1].Array[Steps]);
        PCG pcg = new(stream: 1, seed: 1);
        for (int sample = 0; sample < 5; sample++)
        {
            (int maxDepth, int[] operations, int[] children, int[] parents) = gen.Generate(pcg, null, out _);
            TrackingAllocator tracking = EntityTestSupport.NewTracking();
            using (EcsWorld world = HierarchyTestSupport.NewWorld(tracking, maxDepth))
            {
                RunAgainstModel(world, maxDepth, operations, children, parents, totals);
            }

            tracking.ThrowIfLeaks();
        }

        // Every outcome is reached: parented, refused as a cycle (self included), refused as too deep, cleared.
        Assert.All(totals, count => Assert.True(count > 0, $"outcome counts {string.Join(", ", totals)}"));
    }

    private static void RunAgainstModel(EcsWorld world, int maxDepth, int[] operations, int[] children, int[] parents, int[] totals)
    {
        Entity[] e = HierarchyTestSupport.SpawnMany(world, Entities);
        Dictionary<Entity, Entity> parentOf = [];
        Dictionary<Entity, List<Entity>> childrenOf = [];
        for (int step = 0; step < operations.Length; step++)
        {
            Entity child = e[children[step]];
            Entity parent = e[parents[step]];
            if (operations[step] < 25)
            {
                world.ClearParent(child);
                Detach(parentOf, childrenOf, child);
                totals[3]++;
            }
            else
            {
                string? refusal = Refusal(parentOf, childrenOf, maxDepth, child, parent);
                if (refusal is null)
                {
                    world.SetParent(child, parent);
                    if (!parentOf.TryGetValue(child, out Entity current) || current != parent)
                    {
                        Detach(parentOf, childrenOf, child);
                        parentOf[child] = parent;
                        ListOf(childrenOf, parent).Add(child);
                    }

                    totals[0]++;
                }
                else
                {
                    InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => world.SetParent(child, parent));
                    Assert.Contains(refusal, exception.Message, StringComparison.Ordinal);
                    totals[refusal == "deeper than" ? 2 : 1]++;
                }
            }

            foreach (Entity entity in e)
            {
                bool hasParent = parentOf.TryGetValue(entity, out Entity expectedParent);
                Assert.Equal(hasParent, world.TryGet(entity, out Parent actualParent));
                Assert.Equal(expectedParent, hasParent ? actualParent.Value : Entity.Null);
                Entity[] expectedChildren = childrenOf.TryGetValue(entity, out List<Entity>? list) ? [.. list] : [];
                Assert.Equal(expectedChildren, world.GetChildren(entity).ToArray());
                Assert.Equal(expectedChildren.Length > 0, world.Has<Children>(entity));
            }
        }
    }

    // Why the model refuses the change, as the message's distinguishing text, or null if it allows it.
    private static string? Refusal(Dictionary<Entity, Entity> parentOf, Dictionary<Entity, List<Entity>> childrenOf, int maxDepth, Entity child, Entity parent)
    {
        if (child == parent)
        {
            return "can't be its own parent";
        }

        if (parentOf.TryGetValue(child, out Entity current) && current == parent)
        {
            return null;
        }

        for (Entity node = parent; parentOf.TryGetValue(node, out Entity up); node = up)
        {
            if (up == child)
            {
                return "is a descendant of";
            }
        }

        return Depth(parentOf, parent) + 1 + Height(childrenOf, child) > maxDepth ? "deeper than" : null;
    }

    private static int Depth(Dictionary<Entity, Entity> parentOf, Entity entity) =>
        parentOf.TryGetValue(entity, out Entity up) ? 1 + Depth(parentOf, up) : 0;

    private static int Height(Dictionary<Entity, List<Entity>> childrenOf, Entity entity)
    {
        int height = 0;
        if (childrenOf.TryGetValue(entity, out List<Entity>? list))
        {
            foreach (Entity child in list)
            {
                height = Math.Max(height, 1 + Height(childrenOf, child));
            }
        }

        return height;
    }

    private static void Detach(Dictionary<Entity, Entity> parentOf, Dictionary<Entity, List<Entity>> childrenOf, Entity child)
    {
        if (parentOf.Remove(child, out Entity parent))
        {
            List<Entity> list = childrenOf[parent];
            _ = list.Remove(child);
            if (list.Count == 0)
            {
                _ = childrenOf.Remove(parent);
            }
        }
    }

    private static List<Entity> ListOf(Dictionary<Entity, List<Entity>> childrenOf, Entity parent)
    {
        if (!childrenOf.TryGetValue(parent, out List<Entity>? list))
        {
            list = [];
            childrenOf[parent] = list;
        }

        return list;
    }
}
