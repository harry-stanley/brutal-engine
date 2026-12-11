using System;
using BrutalEngine.Runtime;

namespace HelloWindow;

/// <summary>
/// Entry point: the sample's own options, then the Runtime host. The exit code is the host's (<see cref="HostExitCode"/>),
/// or <see cref="HostExitCode.Usage"/> for a bad sample option, or <see cref="HostExitCode.RuntimeFailure"/> when
/// <c>--exercise-resize</c> couldn't resize the window (<see cref="HelloWindowGame.ExitCode"/>).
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

        HelloWindowGame game = new(options);
        HostRunResult result = GameHost.Execute(game, HelloWindowGame.CreateEngineOptions(options));
        return (int)HelloWindowGame.ExitCode(result.ExitCode, game.ResizeFailed);
    }
}
