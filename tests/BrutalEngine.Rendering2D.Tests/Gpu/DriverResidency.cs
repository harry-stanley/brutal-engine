using System;
using System.Threading;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Vulkan;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Gpu;

/// <summary>
/// The collection of the classes that open real devices. It keeps the Vulkan drivers loaded while they run: one idle device
/// without validation, on a thread of its own, because a device belongs to the thread that created it.
/// </summary>
/// <remarks>
/// <para>
/// Each row has an instance of its own. An instance that is the only one alive loads the drivers when it is created and unloads
/// them when it is destroyed, and on Linux each load of the NVIDIA driver takes a piece of the process's static TLS that
/// unloading never gives back. After about 30 loads the driver can't be loaded any more: the loader reports that as a
/// validation error, and the rows run on another adapter. Held here, the drivers load once, as in
/// <c>BrutalEngine.Graphics.Conformance</c>.
/// </para>
/// <para>The classes of a collection run one after another, so no two rows create instances at the same time either.</para>
/// </remarks>
[CollectionDefinition(nameof(DriverResidency))]
public sealed class DriverResidency : ICollectionFixture<DriverResidency>, IDisposable
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    private readonly ManualResetEventSlim _opened = new();
    private readonly ManualResetEventSlim _release = new();
    private readonly Thread _thread;
    private Exception? _failure;

    /// <summary>Opens the device and waits until it is open. Without one, every row of the collection fails with the reason.</summary>
    public DriverResidency()
    {
        _thread = new Thread(Hold) { IsBackground = true, Name = nameof(DriverResidency) };
        _thread.Start();
        bool opened = _opened.Wait(_timeout, TestContext.Current.CancellationToken);
        if (!opened || _failure is not null)
        {
            _release.Set();
            throw new InvalidOperationException(opened ? "No device could be opened." : $"No device was open after {_timeout}.", _failure);
        }
    }

    /// <summary>Disposes the device, which unloads the drivers.</summary>
    public void Dispose()
    {
        _release.Set();
        if (!_thread.Join(_timeout))
        {
            throw new InvalidOperationException($"The device wasn't disposed after {_timeout}.");
        }

        _opened.Dispose();
        _release.Dispose();
    }

    private void Hold()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        GraphicsDevice? device = null;
        try
        {
            VulkanBackend backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger }).Value;
            device = GraphicsDevice.Create(backend, new GraphicsDeviceOptions { Logger = logger, ApplicationName = nameof(DriverResidency) }).Value;
        }
        catch (Exception exception)
        {
            // An exception that escapes this thread would end the test host. The constructor throws it.
            _failure = exception;
        }
        finally
        {
            _opened.Set();
        }

        _release.Wait();
        device?.Dispose();
    }
}
