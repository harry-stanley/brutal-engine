using System;
using BenchmarkDotNet.Attributes;
using BrutalEngine.Core.Memory;
using BrutalEngine.World;

namespace BrutalEngine.Benchmarks;

/// <summary>
/// The base of every suite: creates its worlds over <see cref="Allocator"/>, so the smoke test can check that each
/// suite's cleanup frees all their native memory.
/// </summary>
/// <remarks>
/// BenchmarkDotNet needs suites to be public, unsealed classes with a parameterless constructor. Each suite builds its
/// worlds in a <c>[GlobalSetup]</c> method and disposes them in <see cref="Dispose(bool)"/>, which BenchmarkDotNet
/// reaches through the global cleanup, <see cref="Dispose()"/>; its benchmark methods
/// return nothing and take no arguments, and none of them is parameterised (the smoke test enforces all of this).
/// </remarks>
public abstract class WorldBenchmark : IDisposable
{
    /// <summary>
    /// The allocator for the suite's worlds; <see langword="null"/> (the default, used for benchmark runs) gives each
    /// world a heap allocator of its own.
    /// </summary>
    internal INativeAllocator? Allocator { get; set; }

    /// <summary>Creates a world over <see cref="Allocator"/>, with room for <paramref name="entityCapacity"/> entities.</summary>
    /// <param name="entityCapacity">The entity slots to reserve up front, so the setup doesn't time slot growth.</param>
    /// <returns>A new world, which the caller disposes.</returns>
    protected EcsWorld CreateWorld(int entityCapacity)
        => new(new WorldOptions { Allocator = Allocator, InitialEntityCapacity = entityCapacity, Name = GetType().Name });

    /// <summary>The global cleanup: disposes the suite's worlds and everything built over them.</summary>
    [GlobalCleanup]
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Disposes what the suite's setup created; safe when the setup didn't run or failed part way.</summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/>.</param>
    protected abstract void Dispose(bool disposing);
}
