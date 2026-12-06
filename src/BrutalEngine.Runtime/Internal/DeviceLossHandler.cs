using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// The host's device-loss rule (docs/design/runtime.md section 4, "Device loss"): remembers how the graphics device was
/// lost, from its <see cref="GraphicsDevice.DeviceLost"/> event, and after each frame recovers a reported loss or names
/// the failure that ends the run.
/// </summary>
/// <remarks>
/// Subscribes to the device's event when created, for the device's life. Used on the main thread by one run; not
/// thread-safe. <see cref="AfterFrame"/> allocates nothing while the device isn't lost.
/// </remarks>
internal sealed class DeviceLossHandler
{
    private readonly GraphicsDevice _device;
    private DeviceLostEventArgs? _loss;

    /// <summary>Starts watching the device's losses.</summary>
    /// <param name="device">The run's graphics device; not owned.</param>
    public DeviceLossHandler(GraphicsDevice device)
    {
        _device = device;
        device.DeviceLost += OnDeviceLost;
    }

    /// <summary>
    /// Whether the device's last loss was to a GPU timeout, a hung GPU (<see cref="DeviceLostEventArgs.TimedOut"/>):
    /// nothing may wait on such a device, so the run abandons it.
    /// </summary>
    public bool TimedOut => _loss?.TimedOut == true;

    /// <summary>
    /// Handles a loss once the frame that saw it has completed: <see cref="GraphicsDevice.Recover"/> for a reported loss,
    /// nothing for a loss to a GPU timeout (recovery would dispose the hung device).
    /// </summary>
    /// <returns>
    /// <see langword="null"/> when the device isn't lost or recovered. Otherwise the <see cref="HostStep.Running"/>
    /// failure that ends the run: <see cref="GraphicsDevice.Recover"/>'s error, or, after a GPU timeout, a
    /// <see cref="ErrorKind.Timeout"/> error naming the call that detected it, with its native code.
    /// </returns>
    public HostFailure? AfterFrame()
    {
        if (!_device.IsLost)
        {
            return null;
        }

        if (_loss is { TimedOut: true } hung)
        {
            return new HostFailure(HostStep.Running, new EngineError(
                ErrorKind.Timeout, $"The GPU stopped responding: {hung.Operation} ran out of the GPU timeout and the device was lost.", hung.NativeCode));
        }

        Result recovered = _device.Recover();
        return recovered.TryGetError(out EngineError error) ? new HostFailure(HostStep.Running, error) : null;
    }

    private void OnDeviceLost(object? sender, DeviceLostEventArgs loss) => _loss = loss;
}
