using Brutal.SdlApi;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Sdl3;

/// <summary>
/// The single helper for SDL and SDL_mixer statuses (docs/design/audio.md section 6, "Status checks"): turns a failed
/// call into an <see cref="ErrorKind.Native"/> error that names the call and carries SDL's error text.
/// </summary>
/// <remarks>
/// Stateless. SDL keeps its error text per thread, and SDL_mixer reports through it too, so a failure is checked on the
/// thread that made the call, before any other SDL call there.
/// </remarks>
internal static class SdlAudioCheck
{
    /// <summary>Checks an SDL bool status, which BRUTAL's raw layer returns as a byte.</summary>
    /// <param name="status">The status: 0 is failure, anything else success.</param>
    /// <param name="call">The native function's name, e.g. <c>"MIX_Init"</c>.</param>
    /// <returns>
    /// Success, or the error <c>"&lt;call&gt; failed: &lt;SDL_GetError text&gt;"</c>, or <c>"&lt;call&gt; failed"</c>
    /// when SDL has no error text.
    /// </returns>
    public static Result Check(byte status, string call) => status != 0 ? Result.Success : Error(call);

    /// <summary>Checks the pointer a native call returned, where <c>NULL</c> is failure.</summary>
    /// <param name="pointer">The returned pointer.</param>
    /// <param name="call">The native function's name.</param>
    /// <returns>The pointer, or the error <see cref="Check"/> gives for <paramref name="call"/> when it is zero.</returns>
    public static Result<nint> NotNull(nint pointer, string call) => pointer != 0 ? pointer : Error(call);

    private static EngineError Error(string call)
    {
        string? text = Sdl.PInvoke.GetError();
        return new EngineError(ErrorKind.Native, string.IsNullOrEmpty(text) ? call + " failed" : call + " failed: " + text);
    }
}
