using System;
using BrutalEngine.Runtime;

namespace SpriteStress;

/// <summary>
/// Entry point: the sample's own options, then the Runtime host. The exit code is the host's (<see cref="HostExitCode"/>),
/// or <see cref="HostExitCode.Usage"/> for a bad sample option.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (!SampleOptions.TryParse(args, out SampleOptions? options, out string? error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(SampleOptions.Usage);
            return (int)HostExitCode.Usage;
        }

        HostRunResult result = GameHost.Execute(new SpriteStressGame(options), SpriteStressGame.CreateEngineOptions(options));
        return (int)result.ExitCode;
    }
}
