using System;
using System.Threading;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// Runs an effect that a game wrote in a slot of a bus, and keeps what it throws from the mixer and from the other effects
/// (docs/design/audio.md section 4, "How the rule is enforced").
/// </summary>
/// <remarks>
/// <para>
/// The block in which the effect throws becomes silence, because it may be half written. From then on the slot passes sound
/// through, and the effect isn't called again but for its disposal.
/// </para>
/// <para>
/// Threading: as every <see cref="BusEffect"/>. The audio thread publishes the exception with one release write, at most once,
/// and the owner thread logs it in <see cref="Report"/>. What the disposal throws waits for that too: the log can throw, and
/// must not keep the other effects and the native memory from being freed.
/// </para>
/// </remarks>
internal sealed class CustomBusEffect : BusEffect
{
    private readonly string _place;
    private readonly LogCategory _log;

    // Null only until the factory has made it.
    private IAudioEffect? _effect;
    private bool _needsReset = true;
    private bool _isBypassed;
    private Exception? _failure;
    private Exception? _disposalFailure;

    /// <summary>Makes the object around an effect that isn't made yet.</summary>
    /// <param name="name">The name the setup gives it.</param>
    /// <param name="bus">The name of its bus.</param>
    /// <param name="slot">Its slot there, from 0 to 3.</param>
    /// <param name="log">Where its failures go.</param>
    internal CustomBusEffect(string name, string bus, int slot, LogCategory log)
    {
        _place = $"The custom effect '{name}' in slot {slot} of bus '{bus}'";
        _log = log;
    }

    /// <summary>Gets whether it was disposed. Owner thread.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Takes over the effect, which is disposed with this one. Owner thread, once. Can't fail.</summary>
    /// <param name="effect">The game's effect. The caller prepares it before its first block.</param>
    internal void Take(IAudioEffect effect) => _effect = effect;

    /// <summary>
    /// Logs what the effect threw on the audio thread and in its disposal, each once. Owner thread. Allocates nothing if there is
    /// nothing. When the log throws, because a sink of it has no memory left, the next call logs what is left.
    /// </summary>
    internal void Report()
    {
        if (Volatile.Read(ref _failure) is { } exception)
        {
            _log.Error($"{_place} threw, so the slot passes sound through until the next ApplySetup: {ExceptionText.Full(exception)}");

            // The audio thread never writes it again.
            _failure = null;
        }

        if (_disposalFailure is { } thrown)
        {
            _log.Error($"{_place} threw when it was disposed: {ExceptionText.Full(thrown)}");
            _disposalFailure = null;
        }
    }

    /// <inheritdoc />
    internal override void Configure(in AudioEffectSettings settings)
    {
        // All a setup has of a custom effect is its name.
    }

    /// <inheritdoc />
    internal override void Process(Span<float> block)
    {
        if (_isBypassed)
        {
            return;
        }

        try
        {
            if (_needsReset)
            {
                _needsReset = false;
                _effect?.Reset();
            }

            _effect?.Process(block);
        }
#pragma warning disable CA1031 // The effect is the game's code, and its bugs must not stop the mixer (docs/design/audio.md section 4): any exception ends the effect, and is logged.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _isBypassed = true;
            block.Clear();
            Volatile.Write(ref _failure, exception);
        }
    }

    /// <inheritdoc />
    /// <remarks>The game's effect gets the call before its next block, where what it throws is caught.</remarks>
    internal override void Reset() => _needsReset = true;

    /// <inheritdoc />
    public override void Dispose()
    {
        IsDisposed = true;
        try
        {
            _effect?.Dispose();
        }
#pragma warning disable CA1031 // One effect's bug must not keep the others and the native memory from being freed (docs/design/audio.md section 9): any exception is logged later instead.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _disposalFailure = exception;
        }
    }
}
