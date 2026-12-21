using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// One slot of the worker-to-owner ring, which carries a stream's failure from the stream worker to the owner thread
/// with the error the worker built (docs/design/audio.md section 4, "Back to the game").
/// </summary>
/// <param name="Voice">The streamed voice that failed.</param>
/// <param name="Error">What went wrong.</param>
internal readonly record struct StreamEventEntry(AudioVoice Voice, EngineError Error);
