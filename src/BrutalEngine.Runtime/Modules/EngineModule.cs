using System;
using System.Diagnostics.CodeAnalysis;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime;

/// <summary>
/// A base class for modules that are both kinds at once: an <see cref="IEngineModule"/> with a start and a stop, and an
/// <see cref="IFrameModule"/> with the per-frame hooks (docs/design/runtime.md section 3). Override only what the module
/// needs.
/// </summary>
/// <remarks>
/// <para>
/// Every member is a virtual no-op: <see cref="Start"/> returns <see cref="Result.Success"/>, and the others do nothing.
/// The registry calls them as it calls any module (see <see cref="IEngineModule"/> and <see cref="IFrameModule"/>), on the
/// main thread.
/// </para>
/// <para>
/// The class holds only its <see cref="Info"/>.
/// </para>
/// </remarks>
public abstract class EngineModule : IEngineModule, IFrameModule
{
    /// <summary>Creates the module with its description.</summary>
    /// <param name="info">The module's name, dependencies and failure policy; returned by <see cref="Info"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="info"/> is <see langword="null"/>.</exception>
    protected EngineModule(ModuleInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        Info = info;
    }

    /// <inheritdoc/>
    public ModuleInfo Info { get; }

    /// <summary>Starts the module. The base returns <see cref="Result.Success"/> and does nothing else.</summary>
    /// <param name="context">The engine context; main thread only.</param>
    /// <returns>Success, or the expected failure that keeps the module from starting (see <see cref="IEngineModule.Start"/>).</returns>
    public virtual Result Start(EngineContext context) => Result.Success;

    /// <summary>Stops the module. The base does nothing.</summary>
    /// <param name="context">The engine context; main thread only.</param>
    [SuppressMessage(
        "Naming",
        "CA1716:Identifiers should not match keywords",
        Justification = "IEngineModule names the pair Start and Stop (docs/design/runtime.md section 3). Stop is a keyword only in Visual Basic, which can still override the member as [Stop].")]
    public virtual void Stop(EngineContext context)
    {
    }

    /// <summary>Begins a frame. The base does nothing.</summary>
    /// <param name="frame">The frame.</param>
    public virtual void BeginFrame(in FrameContext frame)
    {
    }

    /// <summary>Copies what the frame renders out of the world. The base does nothing.</summary>
    /// <param name="frame">The frame.</param>
    public virtual void Extract(in FrameContext frame)
    {
    }

    /// <summary>Prepares the frame's GPU data. The base does nothing.</summary>
    /// <param name="frame">The frame.</param>
    public virtual void Prepare(in FrameContext frame)
    {
    }

    /// <summary>Records the module's rendering. The base does nothing.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="commands">The frame's command list.</param>
    /// <param name="target">The swapchain image and the status of its acquire.</param>
    public virtual void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
    }

    /// <summary>Ends a frame. The base does nothing.</summary>
    /// <param name="frame">The frame.</param>
    public virtual void EndFrame(in FrameContext frame)
    {
    }
}
