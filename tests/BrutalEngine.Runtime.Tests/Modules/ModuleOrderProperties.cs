using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Runtime.Internal;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Runtime.Tests.Modules;

/// <summary>
/// Property tests of the module order (docs/design/runtime.md section 3) over random dependency graphs without cycles.
/// Each property runs a fixed sequence of samples until its coverage guard holds; the deterministic rows in
/// <see cref="ModuleOrderTests"/> pin the same cases (ties against name order, dependants two steps away).
/// </summary>
public sealed class ModuleOrderProperties
{
    private const int MinIterations = 500;
    private const int MaxIterations = 20_000;

    [Fact]
    public void OrderRespectsDependencies()
    {
        int tiesAgainstNameOrder = 0;
        FixedSeed.Run(Graph.Generator, () => tiesAgainstNameOrder > 0, graph =>
        {
            int[] order = ModuleOrder.Sort(graph.Modules);

            int[] position = graph.PositionsOf(order);
            for (int module = 0; module < graph.Count; module++)
            {
                Assert.All(graph.Edges[module], dependency => Assert.True(position[dependency] < position[module]));
            }

            // Of the modules whose dependencies are all placed, the one registered first comes next: so a module registered
            // before the one placed at p, but placed after it, still waited for a dependency at p or later.
            for (int p = 0; p < order.Length; p++)
            {
                for (int q = p + 1; q < order.Length; q++)
                {
                    if (order[q] < order[p])
                    {
                        Assert.Contains(graph.Edges[order[q]], dependency => position[dependency] >= p);
                    }
                }
            }

            Assert.Equal(order, ModuleOrder.Sort(graph.Copy()));
            tiesAgainstNameOrder += graph.HasTieAgainstNameOrder(position) ? 1 : 0;
        });
    }

    [Fact]
    public void Dependants_MatchReachability()
    {
        Gen<(Graph Graph, int Failed)> gen =
            from graph in Graph.Generator
            where graph.Count > 0
            from failed in Gen.Int[0, graph.Count - 1]
            select (graph, failed);

        int indirect = 0;
        FixedSeed.Run(gen, () => indirect > 0, sample =>
        {
            (Graph graph, int failed) = sample;
            int[] order = ModuleOrder.Sort(graph.Modules);
            int[] position = graph.PositionsOf(order);

            int[] dependants = ModuleOrder.Dependants(graph.Modules, order, failed);

            int[] expected = [.. order.Where(module => module != failed && graph.Reaches(module, failed))];
            Assert.Equal(expected, dependants);
            Assert.True(dependants.All(module => position[module] > position[failed]));
            indirect += expected.Any(module => !graph.Edges[module].Contains(failed)) ? 1 : 0;
        });
    }

    /// <summary>
    /// A random graph without cycles: module <c>i</c> may depend only on modules with a lower hidden rank. Names are a
    /// random letter plus the index, so their order disagrees with registration order; some dependencies are named twice.
    /// </summary>
    private sealed record Graph(ModuleInfo[] Modules, int[][] Edges)
    {
        public static readonly Gen<Graph> Generator =
            from count in Gen.OneOf(Gen.Int[0, 3], Gen.Int[0, 12])
            from letters in Gen.Char['a', 'z'].Array[count]
            from ranks in Gen.Int.Array[count]
            from edges in Gen.Int[0, 3].Array[count * count]
            select Create(letters, ranks, edges);

        public int Count => Modules.Length;

        public ModuleInfo[] Copy() =>
            [.. Modules.Select(module => new ModuleInfo { Name = new string(module.Name.AsSpan()), DependsOn = [.. module.DependsOn] })];

        public int[] PositionsOf(int[] order)
        {
            Assert.Equal(Enumerable.Range(0, Count), order.Order());
            int[] position = new int[Count];
            for (int p = 0; p < order.Length; p++)
            {
                position[order[p]] = p;
            }

            return position;
        }

        public bool Reaches(int from, int to)
        {
            bool[] seen = new bool[Count];
            Stack<int> pending = new([from]);
            while (pending.TryPop(out int module))
            {
                foreach (int dependency in Edges[module].Where(dependency => !seen[dependency]))
                {
                    seen[dependency] = true;
                    pending.Push(dependency);
                }
            }

            return seen[to];
        }

        /// <summary>Whether, at some step, two ready modules were registered in the opposite order of their names.</summary>
        public bool HasTieAgainstNameOrder(int[] position)
        {
            for (int p = 0; p < Count; p++)
            {
                int[] ready = [.. Enumerable.Range(0, Count).Where(m => position[m] >= p && Edges[m].All(d => position[d] < p))];
                if (ready.Any(first => ready.Any(later => later > first
                    && string.CompareOrdinal(Modules[later].Name, Modules[first].Name) < 0)))
                {
                    return true;
                }
            }

            return false;
        }

        public override string ToString() =>
            string.Join(' ', Modules.Select(module => module.DependsOn.Count == 0
                ? module.Name
                : module.Name + ":" + string.Join(',', module.DependsOn)));

        private static Graph Create(char[] letters, int[] ranks, int[] edgeKinds)
        {
            int count = letters.Length;
            int[][] edges = new int[count][];
            var modules = new ModuleInfo[count];
            string[] names = [.. letters.Select((letter, index) => $"{letter}{index}")];
            for (int module = 0; module < count; module++)
            {
                List<int> dependsOn = [];
                for (int other = 0; other < count; other++)
                {
                    // Kind 0 or 1: no edge; 2: one edge; 3: the same dependency named twice. Ties go by index.
                    int kind = edgeKinds[module * count + other];
                    if ((ranks[other], other).CompareTo((ranks[module], module)) < 0 && kind >= 2)
                    {
                        dependsOn.AddRange(Enumerable.Repeat(other, kind - 1));
                    }
                }

                edges[module] = [.. dependsOn.Distinct()];
                modules[module] = new ModuleInfo { Name = names[module], DependsOn = [.. dependsOn.Select(other => names[other])] };
            }

            return new Graph(modules, edges);
        }
    }

    /// <summary>
    /// Runs a property over a fixed sequence of CsCheck samples (one PCG stream per iteration from a constant seed): at
    /// least <see cref="MinIterations"/>, then on until the coverage guard holds, at most <see cref="MaxIterations"/>.
    /// Every run checks exactly the same cases, and a failure names the case and how to replay it.
    /// </summary>
    private static class FixedSeed
    {
        private const ulong Seed = 0x0362_5EED_0DE0_0001;

        public static void Run<T>(Gen<T> gen, Func<bool> covered, Action<T> check)
        {
            uint stream = 0;
            for (; stream < MaxIterations && (stream < MinIterations || !covered()); stream++)
            {
                T sample = gen.Generate(new PCG(stream, Seed), null, out _);
                try
                {
                    check(sample);
                }
                catch (Exception exception)
                {
                    throw new XunitException($"Sample {stream} (PCG stream {stream}, seed 0x{Seed:X}) failed: {sample}", exception);
                }
            }

            Assert.True(covered(), $"The coverage guard didn't hold after {stream} samples.");
        }
    }
}
