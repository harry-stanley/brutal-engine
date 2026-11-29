using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;

[assembly: AssemblyFixture(typeof(DriverResidency))]

namespace BrutalEngine.Graphics.Vulkan.Tests.Validation;

/// <summary>
/// Keeps every Vulkan driver loaded for the whole test run: one instance without layers, created before the first test
/// (an assembly fixture) and destroyed after the last.
/// </summary>
/// <remarks>
/// <para>
/// Without it, an instance that is the only one alive loads the drivers at creation and unloads them at destruction. On
/// Linux the NVIDIA driver's <c>libnvidia-tls</c> uses initial-exec TLS, so glibc gives every load of it a piece of the
/// process's static TLS, which unloading doesn't give back. After about 30 loads in one process the loader can't load the
/// driver any more: it reports "...: cannot allocate memory in static TLS block" and "loader_icd_scan: Failed loading
/// library associated with ICD JSON libGLX_nvidia.so.0" as general-type errors, which every validated instance's sink
/// counts, and the RTX drops out of the instance. Held here, the drivers load once: a later instance's load only takes
/// another reference to the loaded libraries.
/// </para>
/// <para>
/// Where there's no loader or no driver (CI's jobs without Vulkan, which run no <c>Gpu</c> tests), there is nothing to
/// keep loaded: the fixture holds nothing, and <see cref="Failure"/> says why.
/// <c>ValidationSinkTests.Create_ManyInstancesInTurn_CountsNoLoaderError</c> fails on a host with a driver when nothing
/// is held.
/// </para>
/// </remarks>
public sealed class DriverResidency : IDisposable
{
    private readonly VulkanInstance? _instance;

    /// <summary>Binds BRUTAL's Vulkan class to the system loader, as every <c>Gpu</c> test does, and creates the instance.</summary>
    public DriverResidency()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        Result<VulkanBackend> backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger });
        if (backend.IsFailure)
        {
            Failure = backend.ToString();
            return;
        }

        Result<VulkanInstance> created = InstanceFactory.Create(new InstanceFactory.Options { ApplicationName = nameof(DriverResidency) }, new VulkanCallGate());
        if (created.TryGetValue(out VulkanInstance? instance))
        {
            _instance = instance;
        }
        else
        {
            Failure = created.ToString();
        }
    }

    /// <summary>Gets whether an instance is held.</summary>
    internal bool IsHeld => _instance is not null;

    /// <summary>Gets why no instance is held, or <see langword="null"/>.</summary>
    internal string? Failure { get; }

    /// <summary>Gets the number of physical devices the held instance enumerated; 0 when none is held.</summary>
    internal int PhysicalDevices => _instance?.Brutal.PhysicalDevices.Length ?? 0;

    /// <summary>Destroys the instance after the last test, which unloads the drivers.</summary>
    public void Dispose() => _instance?.Dispose();
}
