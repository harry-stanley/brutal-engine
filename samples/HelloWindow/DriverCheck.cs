using System;
using BrutalEngine.Core;
using BrutalEngine.Runtime;

namespace HelloWindow;

/// <summary>
/// <c>--require-driver</c>: the graphics device's driver must have the required name, in any case. The check runs when the
/// modules start, after the device is created and before the splash, so it holds however the run ends.
/// </summary>
/// <param name="required">The driver name the device must report.</param>
internal sealed class DriverCheck(string required) : EngineModule(new ModuleInfo { Name = "HelloWindow.DriverCheck" })
{
    /// <summary>Compares the device's driver with the required name.</summary>
    /// <param name="context">The run's context.</param>
    /// <returns>Success, or <see cref="ErrorKind.NotFound"/> naming both drivers, which fails start-up (exit code 3); a run
    /// without a graphics device (<c>--no-graphics</c>) fails the same way.</returns>
    public override Result Start(EngineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? driver = context.Graphics?.Adapter.Driver;
        return string.Equals(driver, required, StringComparison.OrdinalIgnoreCase)
            ? Result.Success
            : new EngineError(ErrorKind.NotFound, $"--require-driver {required}: the device's driver is {driver ?? "none (no graphics device)"}.");
    }
}
