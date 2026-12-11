using BrutalEngine.Core;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;

namespace SpriteStress.Tests.Rendering;

/// <summary>
/// Loses the fake device once: at the end of the game's <paramref name="frame"/>-th frame it makes the next frame's open
/// fail as a lost device does. Allocates nothing in its frame hooks.
/// </summary>
internal sealed class LossProbe(FakeGraphicsBackend backend, int frame) : EngineModule(new ModuleInfo { Name = "Tests.LossProbe" })
{
    private int _frames;

    public bool Lost { get; private set; }

    public override void EndFrame(in FrameContext context)
    {
        if (context.Phase == HostPhase.Running && ++_frames == frame)
        {
            backend.Script.FailNext(FakeBackendOperation.BeginFrame, new EngineError(ErrorKind.Unavailable, "scripted loss", -4));
            Lost = true;
        }
    }
}

/// <summary>A game with one more module, added before the game's own.</summary>
internal sealed class ProbedModules(IGame game, IEngineModule probe) : IGame
{
    public void ConfigureModules(ModuleRegistry modules)
    {
        modules.Add(probe);
        game.ConfigureModules(modules);
    }

    public Result Initialize(EngineContext context) => game.Initialize(context);

    public void Shutdown(EngineContext context) => game.Shutdown(context);
}
