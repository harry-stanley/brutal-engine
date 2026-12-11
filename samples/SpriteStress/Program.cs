using System;
using BrutalEngine.Runtime;

namespace SpriteStress;

/// <summary>
/// Entry point: the sample's own options, then the Runtime host. The exit code is the host's (<see cref="HostExitCode"/>),
/// or <see cref="HostExitCode.Usage"/> for a bad sample option.
/// </summary>
internal static class Program
{
    /// <summary>
    /// The host's options for a run of the sample: the game's (<see cref="SpriteStressGame.CreateEngineOptions"/>) with
    /// <see cref="SampleOptions.PresentMode"/> as the swapchain's present mode.
    /// </summary>
    /// <param name="options">The sample's options.</param>
    /// <returns>New options. Allocates.</returns>
    public static EngineOptions CreateEngineOptions(SampleOptions options)
    {
        EngineOptions engine = SpriteStressGame.CreateEngineOptions(options);
        return engine with { Graphics = engine.Graphics with { PresentMode = options.PresentMode } };
    }

    private static int Main(string[] args)
    {
        if (!SampleOptions.TryParse(args, out SampleOptions? options, out string? error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(SampleOptions.Usage);
            return (int)HostExitCode.Usage;
        }

        HostRunResult result = GameHost.Execute(new SpriteStressGame(options), CreateEngineOptions(options));
        return (int)result.ExitCode;
    }
}
