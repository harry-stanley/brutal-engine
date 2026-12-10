using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan;

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// The one place the suite creates its backend: the Vulkan backend on the system loader, with the suite's allow-list.
/// Every test reaches the backend through here, so a later backend adds itself in this factory and nowhere else.
/// </summary>
internal static class ConformanceBackend
{
    /// <summary>Creates the backend the suite runs against.</summary>
    /// <param name="logger">The logger the backend logs its own messages to (the loader's choice, say).</param>
    /// <returns>The backend, or the backend's failure (for example <see cref="ErrorKind.Unavailable"/> without a loader).</returns>
    public static Result<IGraphicsBackend> Create(Logger logger)
    {
        Result<VulkanBackend> created = VulkanBackend.Create(new VulkanBackendOptions
        {
            AppDirectory = AppContext.BaseDirectory,
            Logger = logger,
            ValidationAllowList = ValidationGuard.VulkanAllowList,
        });
        return created.TryGetValue(out VulkanBackend? backend)
            ? new Result<IGraphicsBackend>(backend)
            : new Result<IGraphicsBackend>(created.Error);
    }
}
