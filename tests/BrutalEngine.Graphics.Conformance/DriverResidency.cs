using System;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Conformance;
using Xunit;

[assembly: AssemblyFixture(typeof(DriverResidency))]

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// Keeps the backend's drivers loaded for the whole run: one device without validation, opened before the first test
/// and disposed after the last, on a thread of its own (a device belongs to the thread that created it).
/// </summary>
/// <remarks>
/// <para>
/// Every conformance device has an instance of its own. An instance that is the only one alive loads the drivers when it
/// is created and unloads them when it is destroyed, and on Linux the NVIDIA driver's <c>libnvidia-tls</c> takes a piece
/// of the process's static TLS on every load that unloading never gives back: after about 30 loads the loader can't load
/// it any more, reports that as a validation error on every validated instance, and the RTX drops out. Held here, the
/// drivers load once (the same rule as <c>BrutalEngine.Graphics.Vulkan.Tests</c>' residency fixture).
/// </para>
/// <para>
/// Where no device can be opened (the build-and-test job has no Vulkan driver, and runs no <c>Gpu</c> test) it holds
/// nothing, and <see cref="Failure"/> says why.
/// </para>
/// </remarks>
public sealed class DriverResidency : IDisposable
{
    private static readonly TimeSpan _threadTimeout = TimeSpan.FromSeconds(60);

    private readonly ManualResetEventSlim _opened = new();
    private readonly ManualResetEventSlim _release = new();
    private readonly Thread _thread;

    /// <summary>Opens the device on the residency thread and waits until it is open, or has failed.</summary>
    public DriverResidency()
    {
        _thread = new Thread(Hold) { IsBackground = true, Name = nameof(DriverResidency) };
        _thread.Start();
        if (!_opened.Wait(_threadTimeout, TestContext.Current.CancellationToken))
        {
            Failure = $"The residency device wasn't open after {_threadTimeout}.";
        }
    }

    /// <summary>Gets whether a device is held.</summary>
    internal bool IsHeld { get; private set; }

    /// <summary>Gets why no device is held, or <see langword="null"/>.</summary>
    internal string? Failure { get; private set; }

    /// <summary>Disposes the device after the last test, which unloads the drivers.</summary>
    public void Dispose()
    {
        _release.Set();
        if (!_thread.Join(_threadTimeout))
        {
            throw new InvalidOperationException($"The residency device wasn't disposed after {_threadTimeout}.");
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
            Result<IGraphicsBackend> backend = ConformanceBackend.Create(logger);
            Result<GraphicsDevice> created = backend.IsSuccess
                ? GraphicsDevice.Create(backend.Value, new GraphicsDeviceOptions { Logger = logger, ApplicationName = nameof(DriverResidency) })
                : new Result<GraphicsDevice>(backend.Error);
            if (created.TryGetValue(out device))
            {
                IsHeld = true;
            }
            else
            {
                Failure = created.Error.ToString();
            }
        }
        catch (Exception exception)
        {
            // An exception escaping this thread would end the test host; the tests that need the device report it.
            Failure = exception.ToString();
        }
        finally
        {
            _opened.Set();
        }

        _release.Wait();
        device?.Dispose();
    }
}
