using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// One slot of the command ring, which carries the owner thread's calls to the audio thread: a 64-byte unmanaged
/// command (docs/design/audio.md section 4, "Command queue").
/// </summary>
/// <remarks>
/// The fields follow the note: what the command does, the voice it targets, the frame it takes effect at and eight
/// parameter words. Each parameter has its own word whatever the kind, and a word the kind doesn't use is 0. What
/// a voice plays doesn't fit here: it's in the <see cref="SourceTable"/>, at the place the source word names. A value copied
/// by the rings; holds no managed reference.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Size = SizeInBytes)]
internal struct AudioCommand
{
    /// <summary>The size of one command, a cache line.</summary>
    internal const int SizeInBytes = 64;

    /// <summary>The word that holds a volume, as <see cref="float"/> bits.</summary>
    internal const int VolumeWord = 0;

    /// <summary>The word that holds a pitch, as <see cref="float"/> bits.</summary>
    internal const int PitchWord = 1;

    /// <summary>The word that holds a pan, as <see cref="float"/> bits.</summary>
    internal const int PanWord = 2;

    /// <summary>The word that holds the length of a fade in seconds, as <see cref="float"/> bits.</summary>
    internal const int FadeWord = 3;

    /// <summary>The word that holds whether the voice is paused: 1 or 0.</summary>
    internal const int PausedWord = 4;

    /// <summary>
    /// The word that holds why a stop ends its voice, as an <see cref="AudioFinishReason"/>; 0 for a stop the game asked for,
    /// which is <see cref="AudioFinishReason.Stopped"/>.
    /// </summary>
    internal const int ReasonWord = 5;

    /// <summary>The word that holds the place of a play's source in the <see cref="SourceTable"/>.</summary>
    internal const int SourceWord = 6;

    /// <summary>What the command does.</summary>
    internal AudioCommandKind Kind;

    /// <summary>
    /// The voice the command targets: its slot and generation. A command can arrive after its voice has finished, so the
    /// audio side compares the generation with its own record of the slot, and drops the command without a report.
    /// </summary>
    internal Handle Voice;

    /// <summary>
    /// The output frame the command takes effect at; one in the past, or negative, is as soon as possible. A play whose
    /// frame has passed also skips the frames it is late by, unless the frame is 0 or negative.
    /// </summary>
    internal long Frame;

    /// <summary>The command's parameters.</summary>
    internal ParameterWords Parameters;

    /// <summary>Stores a <see cref="float"/> parameter's bits.</summary>
    /// <param name="word">The parameter's word, one of the constants above.</param>
    /// <param name="value">The value.</param>
    internal void SetParameter(int word, float value) => Parameters[word] = BitConverter.SingleToUInt32Bits(value);

    /// <summary>Reads a parameter that was stored as a <see cref="float"/>'s bits.</summary>
    /// <param name="word">The parameter's word, one of the constants above.</param>
    internal readonly float GetParameter(int word) => BitConverter.UInt32BitsToSingle(Parameters[word]);

    /// <summary>Eight 32-bit parameter words.</summary>
    [InlineArray(8)]
    internal struct ParameterWords
    {
        private uint _word;
    }
}
