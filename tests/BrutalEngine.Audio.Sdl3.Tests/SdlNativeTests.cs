using Xunit;

namespace BrutalEngine.Audio.Sdl3.Tests;

/// <summary>
/// Every test that calls SDL or SDL_mixer: their state (subsystems, hints, environment, error text) is process-wide, so
/// these never run in parallel with each other. No fixture keeps SDL alive.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SdlNativeTests
{
    public const string Name = "SDL";
}
