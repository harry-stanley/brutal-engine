using BrutalEngine.Core;

namespace BrutalEngine.Audio;

/// <summary>A handle to one scope: a group of voices the audio engine pauses, fades or stops together.</summary>
/// <param name="Value">
/// The generational handle of the scope's slot. <see cref="Handle.Null"/> (the <c>default</c>) is no scope.
/// </param>
/// <remarks>
/// <para>
/// This type is the value only: the audio engine issues scope handles and decides when one is stale
/// (docs/design/audio.md section 1). <c>default(AudioScope)</c> is <see cref="IsNone"/>; a scope made from any
/// non-null <see cref="Handle"/> isn't.
/// </para>
/// <para>
/// Equality compares <see cref="Value"/>, so two scopes are equal exactly when their handles have the same index and
/// generation. Immutable and safe to use from any thread. No member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct AudioScope(Handle Value)
{
    /// <summary>Whether this is no scope: <see cref="Value"/> is <see cref="Handle.Null"/>.</summary>
    /// <value>
    /// <see langword="true"/> for <c>default(AudioScope)</c>; <see langword="false"/> for any non-null handle, index 0
    /// included. Allocates nothing.
    /// </value>
    public bool IsNone => Value.IsNull;
}
