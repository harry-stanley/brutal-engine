using System;
using System.Collections.Generic;
using Brutal.SdlApi;
using Xunit;

namespace BrutalEngine.Audio.Sdl3.Tests;

/// <summary>
/// Takes the host's audio driver variables out of the process's environment while the SDL tests run and puts them back
/// afterwards. SDL lets either of them win over every driver a test names, and clearing them in SDL's own copy of the
/// environment isn't enough: SDL_Quit drops that copy, and the next SDL call rebuilds it from the process's.
/// </summary>
public sealed class HostAudioDriverCleared : IDisposable
{
    private readonly Dictionary<string, string> _values = [];

    public HostAudioDriverCleared()
    {
        // The second is SDL 2's name, which SDL 3 still reads when the first isn't set.
        foreach (string name in (string[])["SDL_AUDIO_DRIVER", "SDL_AUDIODRIVER"])
        {
            // These change SDL's copy and the process's environment. "Unsafe" is about other threads reading the
            // environment meanwhile; no other test runs beside this collection.
            if (Sdl.PInvoke.GetenvUnsafe(name) is { } value)
            {
                _values.Add(name, value);
                Assert.Equal(0, Sdl.PInvoke.UnsetenvUnsafe(name));
            }
        }
    }

    public void Dispose()
    {
        foreach ((string name, string value) in _values)
        {
            Assert.Equal(0, Sdl.PInvoke.SetenvUnsafe(name, value, 1));
        }
    }
}
