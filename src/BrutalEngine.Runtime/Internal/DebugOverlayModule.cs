using System;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay;
using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// The host's wrapper around the debug overlay (docs/design/runtime.md section 9, docs/design/debug-overlay.md section
/// 6): an engine module named <c>DebugOverlay</c> that creates the overlay at start and disposes it at stop.
/// </summary>
/// <remarks>
/// The host adds it first, so it starts first; a failed start degrades it. Main thread only, as every module.
/// <see cref="Start"/> allocates the overlay.
/// </remarks>
internal sealed class DebugOverlayModule : EngineModule
{
    /// <summary>The module's name.</summary>
    internal const string ModuleName = "DebugOverlay";

    private readonly Func<OverlayOptions, Result<OverlayDriver>> _create;
    private OverlayDriver? _overlay;

    /// <summary>Creates the module; nothing is created until <see cref="Start"/>.</summary>
    /// <param name="create">Creates the overlay from its options; <see langword="null"/> for the real <see cref="Overlay"/>.</param>
    public DebugOverlayModule(Func<OverlayOptions, Result<OverlayDriver>>? create = null)
        : base(new ModuleInfo { Name = ModuleName, OnStartFailure = ModuleFailurePolicy.Degradable })
    {
        _create = create ?? CreateOverlay;
    }

    /// <summary>
    /// Creates the overlay over the context's graphics device, platform, main window, logger and log tail; returns the
    /// overlay's failure unchanged.
    /// </summary>
    public override Result Start(EngineContext context)
    {
        Result<OverlayDriver> created = _create(new OverlayOptions
        {
            Device = context.Graphics!,
            Platform = context.Platform,
            Window = context.Window!,
            Logger = context.Logger,
            LogTail = context.LogTail,
        });
        if (!created.TryGetValue(out OverlayDriver? overlay))
        {
            return created.ToResult();
        }

        _overlay = overlay;
        return Result.Success;
    }

    /// <summary>Disposes the overlay; the host stops the modules before it disposes the device and the window.</summary>
    public override void Stop(EngineContext context)
    {
        OverlayDriver? overlay = _overlay;
        _overlay = null;
        overlay?.Close();
    }

    // The real overlay behind the driver.
    private static Result<OverlayDriver> CreateOverlay(OverlayOptions options)
    {
        Result<Overlay> created = Overlay.Create(options);
        return created.TryGetValue(out Overlay? overlay) ? new RealOverlay(overlay) : created.Error;
    }

    /// <summary>The overlay calls the module makes: the real <see cref="Overlay"/>, or a test's stand-in.</summary>
    /// <remarks>An abstract class rather than an interface, so each frame's calls are virtual calls.</remarks>
    internal abstract class OverlayDriver
    {
        /// <inheritdoc cref="Overlay.Capture"/>
        public abstract OverlayCapture Capture { get; }

        /// <inheritdoc cref="Overlay.BeginFrame(in OverlayInput)"/>
        public abstract void BeginFrame(in OverlayInput input);

        /// <inheritdoc cref="Overlay.Layout(in OverlayStats)"/>
        public abstract void Layout(in OverlayStats stats);

        /// <inheritdoc cref="Overlay.Record(CommandList, in OverlayTarget)"/>
        public abstract Result<OverlayRecordStats> Record(CommandList commands, in OverlayTarget target);

        /// <inheritdoc cref="Overlay.Dispose"/>
        public abstract void Close();
    }

    // Forwards each call to the real overlay.
    private sealed class RealOverlay(Overlay overlay) : OverlayDriver
    {
        public override OverlayCapture Capture => overlay.Capture;

        public override void BeginFrame(in OverlayInput input) => overlay.BeginFrame(in input);

        public override void Layout(in OverlayStats stats) => overlay.Layout(in stats);

        public override Result<OverlayRecordStats> Record(CommandList commands, in OverlayTarget target) => overlay.Record(commands, in target);

        public override void Close() => overlay.Dispose();
    }
}
