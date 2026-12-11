using System;
using System.Runtime.CompilerServices;

namespace BrutalEngine.Runtime.Crash;

/// <summary>
/// The run's handler for exceptions that no code catches on threads other than the main thread
/// (docs/design/runtime.md section 6, "Caught where"): registered on <see cref="AppDomain.UnhandledException"/> at the
/// <see cref="HostStep.Logging"/> step, removed when the run ends, whatever ends it.
/// </summary>
/// <remarks>
/// The handler hands the exception to the run's report callback on the throwing thread, which writes a crash report
/// with no message box; the runtime then ends the process with its own exit code. A thrown object that isn't an
/// <see cref="Exception"/> arrives wrapped in a <see cref="System.Runtime.CompilerServices.RuntimeWrappedException"/>.
/// The handler never throws. <see cref="Register"/> and <see cref="Unregister"/> are called on the main thread; the
/// handler runs on any thread. Allocates when it runs.
/// </remarks>
internal sealed class OtherThreadCrashHandler
{
    private readonly Action<Exception> _report;
    private readonly Action<UnhandledExceptionEventHandler> _add;
    private readonly Action<UnhandledExceptionEventHandler> _remove;
    private readonly UnhandledExceptionEventHandler _handler;
    private bool _registered;

    /// <summary>Creates the handler, not yet registered.</summary>
    /// <param name="report">Writes the report of an exception, on the calling thread.</param>
    /// <param name="add">Registers a handler: <see cref="AppDomain.UnhandledException"/>'s add, or a test's stand-in.</param>
    /// <param name="remove">Removes a handler <paramref name="add"/> registered.</param>
    public OtherThreadCrashHandler(
        Action<Exception> report,
        Action<UnhandledExceptionEventHandler> add,
        Action<UnhandledExceptionEventHandler> remove)
    {
        _report = report;
        _add = add;
        _remove = remove;
        _handler = OnUnhandledException;
    }

    /// <summary>Registers <see cref="OnUnhandledException"/>; does nothing when it is registered already.</summary>
    public void Register()
    {
        if (!_registered)
        {
            _add(_handler);
            _registered = true;
        }
    }

    /// <summary>Removes <see cref="OnUnhandledException"/>; does nothing when it isn't registered.</summary>
    public void Unregister()
    {
        if (_registered)
        {
            _registered = false;
            _remove(_handler);
        }
    }

    /// <summary>Reports the unhandled exception; never throws.</summary>
    /// <param name="sender">The event's source; not used.</param>
    /// <param name="args">The event's arguments: the thrown object.</param>
    public void OnUnhandledException(object? sender, UnhandledExceptionEventArgs args)
    {
        try
        {
            _report(args.ExceptionObject as Exception ?? new RuntimeWrappedException(args.ExceptionObject));
        }
#pragma warning disable CA1031 // An exception thrown from this handler would replace the one being reported: whatever the report throws is dropped.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
