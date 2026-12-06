using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Tests.Entities;
using BrutalEngine.World.Tests.Hierarchy;
using BrutalEngine.World.Transforms;
using CsCheck;
using Xunit;

namespace BrutalEngine.World.Tests.Transforms;

/// <summary>
/// <see cref="TransformSystem"/> over random hierarchies against a reference that shares no code with it:
/// a parent array and plain recursion over it (docs/design/world.md, section 8, "Propagation").
/// </summary>
public sealed class TransformSystemProperties
{
    private const int Samples = 20;
    private const int Frames = 4;
    private const int MaxDepth = 6;

    /// <summary>
    /// Twenty samples from a pinned PCG stream and seed, each 80 to 200 entities with random transform components and
    /// parents, run for four frames with random local writes, re-parents and parent clears between frames. After every
    /// frame each entity's world matrix equals the reference's exactly; every entity carries a wide component, so
    /// every sample's archetypes reach a second chunk (checked).
    /// </summary>
    [Fact]
    public void MatchesReference()
    {
        var gen = Gen.Select(Gen.Int[80, 200], Gen.Int[0, 99].Array[200], Gen.Int[0, 1000].Array[200], Gen.Float[-4f, 4f].Array[Frames * 200 * 5]);
        PCG pcg = new(stream: 1, seed: 1);
        int multiChunkSamples = 0;
        for (int sample = 0; sample < Samples; sample++)
        {
            (int count, int[] kinds, int[] links, float[] numbers) = gen.Generate(pcg, null, out _);
            TrackingAllocator tracking = EntityTestSupport.NewTracking();
            using (EcsWorld world = HierarchyTestSupport.NewWorld(tracking))
            {
                Model model = new(world, count, kinds, links, numbers);
                _ = TransformSystemTests.Install(world, out Schedule schedule);
                for (int frame = 0; frame < Frames; frame++)
                {
                    if (frame > 0)
                    {
                        model.Mutate(frame);
                    }

                    schedule.Run(TimeSpan.Zero);
                    world.AdvanceChangeTick();
                    model.AssertMatches();
                }

                multiChunkSamples += model.ReachedSecondChunk() ? 1 : 0;
            }

            tracking.ThrowIfLeaks();
        }

        Assert.Equal(Samples, multiChunkSamples);
    }

    /// <summary>The reference: which components each entity has, its local, and its parent's index (-1 for none).</summary>
    private sealed class Model
    {
        private readonly EcsWorld _world;
        private readonly Entity[] _entities;
        private readonly bool[] _hasLocal;
        private readonly bool[] _hasWorld;
        private readonly LocalTransform2D[] _locals;
        private readonly int[] _parents;
        private readonly int[] _links;
        private readonly float[] _numbers;
        private int _next;

        public Model(EcsWorld world, int count, int[] kinds, int[] links, float[] numbers)
        {
            _world = world;
            _links = links;
            _numbers = numbers;
            _entities = new Entity[count];
            _hasLocal = new bool[count];
            _hasWorld = new bool[count];
            _locals = new LocalTransform2D[count];
            _parents = new int[count];
            for (int k = 0; k < count; k++)
            {
                // Mostly both components; some with one, some with none.
                _hasLocal[k] = kinds[k] < 70 || (kinds[k] >= 80 && kinds[k] < 90);
                _hasWorld[k] = kinds[k] < 80;
                _locals[k] = NextLocal();
                _entities[k] = (_hasLocal[k], _hasWorld[k]) switch
                {
                    (true, true) => world.Spawn(_locals[k], new WorldTransform2D { Matrix = TransformSystemTests.Sentinel }, default(Ballast)),
                    (true, false) => world.Spawn(_locals[k], default(Ballast)),
                    (false, true) => world.Spawn(new WorldTransform2D { Matrix = TransformSystemTests.Sentinel }, default(Ballast)),
                    _ => world.Spawn(default(Ballast)),
                };
                _parents[k] = -1;
                Link(k, links[k]);
            }
        }

        /// <summary>Between frames: new locals for about a third, and a re-parent or a clear for about a tenth.</summary>
        public void Mutate(int frame)
        {
            for (int k = 0; k < _entities.Length; k++)
            {
                int roll = _links[(k + (frame * 37)) % _links.Length];
                if (_hasLocal[k] && roll % 3 == 0)
                {
                    _locals[k] = NextLocal();
                    _world.Write<LocalTransform2D>(_entities[k]) = _locals[k];
                }

                if (roll % 10 == 1 && _parents[k] >= 0)
                {
                    _world.ClearParent(_entities[k]);
                    _parents[k] = -1;
                }
                else if (roll % 10 == 2)
                {
                    Link(k, roll);
                }
            }
        }

        public void AssertMatches()
        {
            for (int k = 0; k < _entities.Length; k++)
            {
                if (_hasWorld[k])
                {
                    Matrix3x2 expected = _hasLocal[k] ? Expected(k) : TransformSystemTests.Sentinel;
                    Assert.Equal(expected, _world.Get<WorldTransform2D>(_entities[k]).Matrix);
                }
                else
                {
                    Assert.False(_world.Has<WorldTransform2D>(_entities[k]));
                }
            }
        }

        public bool ReachedSecondChunk()
        {
            foreach (Entity entity in _entities)
            {
                if (_world.Archetypes[_world.Entities.Validate(entity).Archetype].Chunks.ChunkCount > 1)
                {
                    return true;
                }
            }

            return false;
        }

        // The reference rule, by recursion: the local's matrix times the parent's world matrix when the parent has
        // both components, and times the identity otherwise.
        private Matrix3x2 Expected(int k)
        {
            int parent = _parents[k];
            Matrix3x2 parentMatrix = parent >= 0 && _hasLocal[parent] && _hasWorld[parent] ? Expected(parent) : Matrix3x2.Identity;
            return _locals[k].ToMatrix() * parentMatrix;
        }

        // Parents an entity to an earlier one (so no cycle) about three times in five, within the depth limit.
        private void Link(int k, int roll)
        {
            if (k == 0 || roll % 5 >= 3)
            {
                return;
            }

            int parent = roll % k;
            if (Depth(parent) + Height(k) < MaxDepth)
            {
                _world.SetParent(_entities[k], _entities[parent]);
                _parents[k] = parent;
            }
        }

        private int Depth(int k) => _parents[k] < 0 ? 0 : 1 + Depth(_parents[k]);

        // The longest path down from k, through the entities parented to it.
        private int Height(int k)
        {
            int height = 0;
            for (int other = 0; other < _parents.Length; other++)
            {
                if (_parents[other] == k)
                {
                    height = Math.Max(height, 1 + Height(other));
                }
            }

            return height;
        }

        private LocalTransform2D NextLocal()
        {
            float x = Take();
            float y = Take();
            float rotation = Take();
            float scaleX = Take();
            float scaleY = Take();
            return new LocalTransform2D { Position = new Vector2(x * 10f, y * 10f), Rotation = rotation, Scale = new Vector2(scaleX, scaleY) };
        }

        private float Take() => _numbers[_next++ % _numbers.Length];
    }

    /// <summary>A wide component every entity carries, so an archetype's chunk holds about sixteen rows.</summary>
    [InlineArray(118)]
    private struct Ballast : IComponent
    {
        private long _element;

        public static ComponentInfo Info { get; } = EntityComponents.InfoFor(typeof(Ballast).FullName!);
    }
}
