using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// The host's device-loss rule (docs/design/runtime.md section 4, "Device loss"): after each frame, recovers a lost
/// graphics device or names the failure that ends the run.
/// </summary>
/// <remarks>
/// Used on the main thread by one run; not thread-safe. <see cref="AfterFrame"/> allocates nothing while the device isn't
/// lost.
/// </remarks>
internal sealed class DeviceLossHandler
{
    private readonly GraphicsDevice _device;

    /// <summary>Prepares the rule for the run's device.</summary>
    /// <param name="device">The run's graphics device; not owned.</param>
    public DeviceLossHandler(GraphicsDevice device) => _device = device;

    /// <summary>Handles a loss once the frame that saw it has completed: <see cref="GraphicsDevice.Recover"/>.</summary>
    /// <returns>
    /// <see langword="null"/> when the device isn't lost or recovered. Otherwise the <see cref="HostStep.Running"/>
    /// failure that ends the run: <see cref="GraphicsDevice.Recover"/>'s error.
    /// </returns>
    public HostFailure? AfterFrame()
    {
        if (!_device.IsLost)
        {
            return null;
        }

        Result recovered = _device.Recover();
        return recovered.TryGetError(out EngineError error) ? new HostFailure(HostStep.Running, error) : null;
    }
}
