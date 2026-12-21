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
/// parameter words whose meaning depends on <see cref="Kind"/>. The kinds arrive with the calls that queue them. A value
/// copied by the rings; holds no managed reference.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Size = SizeInBytes)]
internal struct AudioCommand
{
    /// <summary>The size of one command, a cache line.</summary>
    internal const int SizeInBytes = 64;

    /// <summary>What the command does.</summary>
    internal int Kind;

    /// <summary>The voice the command targets: its slot and generation.</summary>
    internal Handle Voice;

    /// <summary>The output frame the command takes effect at.</summary>
    internal long Frame;

    /// <summary>The command's parameters.</summary>
    internal ParameterWords Parameters;

    /// <summary>Eight 32-bit parameter words.</summary>
    [InlineArray(8)]
    internal struct ParameterWords
    {
        private uint _word;
    }
}
