using System;
using BrutalEngine.Core;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using SpriteStress.Rendering;

namespace SpriteStress.Tests.Rendering;

/// <summary>
/// Scripts the fake backend once: at the end of the game's <paramref name="frame"/>-th frame it runs
/// <paramref name="script"/>, by default making the next frame's open fail as a lost device does. Allocates nothing in
/// its frame hooks.
/// </summary>
internal sealed class LossProbe(FakeGraphicsBackend backend, int frame, Action<FakeBackendScript>? script = null) : EngineModule(new ModuleInfo { Name = "Tests.LossProbe" })
{
    private int _frames;

    public bool Lost { get; private set; }

    public override void EndFrame(in FrameContext context)
    {
        if (context.Phase == HostPhase.Running && ++_frames == frame)
        {
            if (script is null)
            {
                backend.Script.FailNext(FakeBackendOperation.BeginFrame, new EngineError(ErrorKind.Unavailable, "scripted loss", -4));
            }
            else
            {
                script(backend.Script);
            }

            Lost = true;
        }
    }
}

/// <summary>
/// A game with one more module, added before the game's own; keeps the run's <see cref="SpriteRenderer"/>, if any, at
/// shutdown.
/// </summary>
internal sealed class ProbedModules(IGame game, IEngineModule probe) : IGame
{
    public SpriteRenderer? Renderer { get; private set; }

    public void ConfigureModules(ModuleRegistry modules)
    {
        modules.Add(probe);
        game.ConfigureModules(modules);
    }

    public Result Initialize(EngineContext context) => game.Initialize(context);

    public void Shutdown(EngineContext context)
    {
        Renderer = context.Modules.TryGet(out SpriteRenderer? renderer) ? renderer : null;
        game.Shutdown(context);
    }
}
