using System;
using System.IO;
using System.Reflection;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: Parallelization(Mode = ParallelMode.None)]

namespace BrutalEngine.Graphics.Vulkan.Tests;

/// <summary>
/// No two tests of this project run at the same time (docs/design/graphics-vulkan.md section 15, "One test at a time").
/// An instance loads every installed driver, and Mesa's lavapipe (seen in 26.3.1) crashes the process when one thread
/// creates any instance while another asks a lavapipe device for its memory budget. Its source has the same fault when
/// an instance is destroyed; no run has shown that crash. VMA asks when it creates an allocator and again as it
/// allocates and frees, so the tests can't avoid the overlap by locking creation alone.
/// </summary>
public sealed class DeviceLifetimeSchemeTests
{
    // The assembly's setting covers every class, a new one included. xUnit lets a configuration file next to the test
    // host override it, so there must be none.
    [Fact]
    public void EveryClassOpeningADevice_IsSerialised()
    {
        ParallelizationAttribute? setting = typeof(DeviceLifetimeSchemeTests).Assembly.GetCustomAttribute<ParallelizationAttribute>();

        Assert.Equal(ParallelMode.None, setting?.GetMode());
        Assert.Empty(Directory.GetFiles(AppContext.BaseDirectory, "*xunit.runner.json"));
        Assert.Empty(Directory.GetFiles(AppContext.BaseDirectory, "*testconfig.json"));
    }
}
