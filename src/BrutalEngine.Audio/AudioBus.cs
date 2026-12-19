using BrutalEngine.Core;

namespace BrutalEngine.Audio;

/// <summary>A handle to one bus of the audio engine's mixer: a named mixing stage that voices and other buses feed.</summary>
/// <param name="Value">
/// The generational handle of the bus's slot. <see cref="Handle.Null"/> (the <c>default</c>) is no bus.
/// </param>
/// <remarks>
/// <para>
/// This type is the value only: the audio engine issues bus handles and decides when one is stale
/// (docs/design/audio.md section 1). <c>default(AudioBus)</c> is <see cref="IsNone"/>; a bus made from any non-null
/// <see cref="Handle"/> isn't.
/// </para>
/// <para>
/// Equality compares <see cref="Value"/>, so two buses are equal exactly when their handles have the same index and
/// generation. Immutable and safe to use from any thread. No member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct AudioBus(Handle Value)
{
    /// <summary>Whether this is no bus: <see cref="Value"/> is <see cref="Handle.Null"/>.</summary>
    /// <value>
    /// <see langword="true"/> for <c>default(AudioBus)</c>; <see langword="false"/> for any non-null handle, index 0
    /// included. Allocates nothing.
    /// </value>
    public bool IsNone => Value.IsNull;
}
