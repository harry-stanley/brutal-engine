using BrutalEngine.Core;

namespace BrutalEngine.Audio;

/// <summary>A handle to one voice: one sound the audio engine plays.</summary>
/// <param name="Value">
/// The generational handle of the voice's slot. <see cref="Handle.Null"/> (the <c>default</c>) is no voice.
/// </param>
/// <remarks>
/// <para>
/// This type is the value only: the audio engine issues voice handles and decides when one has finished or is stale
/// (docs/design/audio.md section 1). <c>default(AudioVoice)</c> is <see cref="IsNone"/>; a voice made from any
/// non-null <see cref="Handle"/> isn't.
/// </para>
/// <para>
/// Equality compares <see cref="Value"/>, so two voices are equal exactly when their handles have the same index and
/// generation. Immutable and safe to use from any thread. No member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct AudioVoice(Handle Value)
{
    /// <summary>Whether this is no voice: <see cref="Value"/> is <see cref="Handle.Null"/>.</summary>
    /// <value>
    /// <see langword="true"/> for <c>default(AudioVoice)</c>; <see langword="false"/> for any non-null handle, index 0
    /// included. Allocates nothing.
    /// </value>
    public bool IsNone => Value.IsNull;
}
