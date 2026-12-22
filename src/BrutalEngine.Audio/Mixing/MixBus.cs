namespace BrutalEngine.Audio.Mixing;

/// <summary>The mixer's own record of a bus, in native memory.</summary>
/// <remarks>Audio thread only, once the graph is made. Allocates nothing.</remarks>
internal struct MixBus
{
    /// <summary>The slot of the bus it feeds; -1 for <c>master</c>, which feeds the output.</summary>
    internal int Parent;

    /// <summary>What the samples of its left side are multiplied by on their way there: the volume times the balance.</summary>
    internal float Left;

    /// <summary>The same for its right side.</summary>
    internal float Right;

    /// <summary>
    /// Whether nothing of it gets there, because it is muted or not audible beside the soloed buses. The buses that feed it go
    /// on all the same.
    /// </summary>
    internal bool IsSilent;

    /// <summary>Whether an effect runs in any of its slots. Such a bus is processed in every block, silent or not.</summary>
    internal bool HasEffects;

    /// <summary>
    /// Whether its samples are those of the block at hand, because something was added to it or its effects have run, on
    /// silence too. If not, they are those of an earlier block.
    /// </summary>
    internal bool HasSound;
}
