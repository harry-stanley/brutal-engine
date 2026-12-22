namespace BrutalEngine.Audio.Mixing;

/// <summary>The mixer's own record of a bus, in native memory.</summary>
/// <remarks>Audio thread only, once the graph is made. Allocates nothing.</remarks>
internal struct MixBus
{
    /// <summary>The slot of the bus it feeds; -1 for <c>master</c>, which feeds the output.</summary>
    internal int Parent;

    /// <summary>What its samples are multiplied by on their way there.</summary>
    internal float Volume;

    /// <summary>Whether anything was added to it in the block at hand. If not, its samples are those of an earlier block.</summary>
    internal bool HasSound;
}
