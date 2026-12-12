using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;

namespace BrutalEngine.Aot.Smoke;

/// <summary>
/// Entry point for the native-stack smoke harness.
/// </summary>
/// <remarks>
/// Usage: <c>BrutalEngine.Aot.Smoke vulkan-offscreen [options]</c> or <c>BrutalEngine.Aot.Smoke graphics-vulkan
/// [--vulkan-loader &lt;path&gt;]</c> or <c>BrutalEngine.Aot.Smoke graphics-device</c> or <c>BrutalEngine.Aot.Smoke world</c>
/// or <c>BrutalEngine.Aot.Smoke generated-system-first-run</c> or <c>BrutalEngine.Aot.Smoke overlay-offscreen</c>; the
/// options are listed in the usage text.
/// Exit codes are listed in <see cref="ExitCode"/>.
/// </remarks>
internal static class Program
{
    private const string Usage =
        """
        Usage: BrutalEngine.Aot.Smoke vulkan-offscreen [options]
          --require-cpu              accept only a CPU (software) device, e.g. lavapipe
          --require-driver <name>    accept only a device whose VkDriverId has exactly this name, in any case,
                                     e.g. NvidiaProprietary or MesaLlvmpipe
          --vulkan-loader <path>     load the Vulkan loader from this absolute path before BRUTAL looks for one
          --inject-validation-error  record an invalid barrier on purpose; validation must report it (exit 2)
        Usage: BrutalEngine.Aot.Smoke graphics-vulkan [--vulkan-loader <path>]
          create the engine's Vulkan backend, which chooses the loader, and check the decision it logs
          --vulkan-loader <path>     the loader the backend must use (VulkanBackendOptions.LoaderPath), absolute
        Usage: BrutalEngine.Aot.Smoke graphics-device
          render and read back three offscreen frames through GraphicsDevice with validation; no options
        Usage: BrutalEngine.Aot.Smoke world
          run a world with generated components and systems for 60 frames, then check its sums and leaks; no options
        Usage: BrutalEngine.Aot.Smoke generated-system-first-run
          run a schedule, add a generated system, and check its first run allocates no managed bytes; no options
        Usage: BrutalEngine.Aot.Smoke overlay-offscreen
          draw the debug overlay's deterministic frame offscreen with validation and compare it with its golden image;
          no options
        """;

    private static int Main(string[] args)
    {
        Console.WriteLine($"BrutalEngine.Aot.Smoke on {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        Console.WriteLine($".NET {Environment.Version}");

        // ADR-0011: BRUTAL's string-builder pool must run on the pinned ObjectPool 11.0.0 GA release in every run.
        int probe = ObjectPoolProbe.Run(Console.Out);
        if (probe != (int)ExitCode.Pass)
        {
            Console.WriteLine($"FAIL ({(ExitCode)probe})");
            return probe;
        }

        SmokeOptions? options = null;
        string? loaderPath = null;
        // The scenarios that take no options.
        string? plain = args.Length > 0 && args[0] is GraphicsDeviceScenario.Name or WorldScenario.Name or GeneratedSystemFirstRunScenario.Name or OverlayOffscreenScenario.Name
            ? args[0]
            : null;
        string error = $"{plain} takes no options.";
        bool parsed = plain is not null ? args.Length == 1
            : args.Length > 0 && args[0] == GraphicsVulkanScenario.Name
            ? GraphicsVulkanScenario.TryParse(args.AsSpan(1), out loaderPath, out error)
            : TryParse(args, out options, out error);
        if (!parsed)
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(Usage);
            return (int)ExitCode.Usage;
        }

        try
        {
            ExitCode result = plain == WorldScenario.Name ? WorldScenario.Run()
                : plain == GeneratedSystemFirstRunScenario.Name ? GeneratedSystemFirstRunScenario.Run()
                : plain == OverlayOffscreenScenario.Name ? OverlayOffscreenScenario.Run()
                : plain is not null ? GraphicsDeviceScenario.Run()
                : options is null ? GraphicsVulkanScenario.Run(loaderPath) : VulkanOffscreenScenario.Run(options);
            Console.WriteLine(result == ExitCode.Pass ? "PASS" : $"FAIL ({result})");
            return (int)result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.WriteLine($"FAIL (setup): {exception}");
            return (int)ExitCode.SetupFailure;
        }
    }

    private static bool TryParse(string[] args, [NotNullWhen(true)] out SmokeOptions? options, out string error)
    {
        options = null;
        error = string.Empty;
        if (args.Length == 0 || args[0] != "vulkan-offscreen")
        {
            error = "Expected the scenario name 'vulkan-offscreen', 'graphics-vulkan', 'graphics-device', 'world', 'generated-system-first-run' or 'overlay-offscreen'.";
            return false;
        }

        bool requireCpu = false;
        VkDriverId? requireDriver = null;
        string? vulkanLoader = null;
        bool injectValidationError = false;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--require-cpu":
                    requireCpu = true;
                    break;
                case "--inject-validation-error":
                    injectValidationError = true;
                    break;
                case "--require-driver" when i + 1 < args.Length:
                    string name = args[++i];
                    if (!TryParseDriverName(name, out VkDriverId driver))
                    {
                        error = $"'{name}' is not a VkDriverId name.";
                        return false;
                    }

                    requireDriver = driver;
                    break;
                case "--vulkan-loader" when i + 1 < args.Length:
                    vulkanLoader = args[++i];
                    if (!Path.IsPathFullyQualified(vulkanLoader))
                    {
                        error = $"--vulkan-loader needs an absolute path, got '{vulkanLoader}'.";
                        return false;
                    }

                    break;
                default:
                    error = $"Unknown option or missing value: '{args[i]}'.";
                    return false;
            }
        }

        options = new SmokeOptions(requireCpu, requireDriver, vulkanLoader, injectValidationError);
        return true;
    }

    // Exactly one enum member name (any case). Enum.TryParse alone also accepts numbers, surrounding whitespace and
    // comma-separated lists whose values it ORs together (AmdProprietary,AmdOpenSource is MESARadv), any of which could
    // silently select a different real driver. MaxEnum is VK_DRIVER_ID_MAX_ENUM, a sentinel that no driver reports, so
    // it is not a driver name; any other name ending in MaxEnum would be a sentinel too.
    private static bool TryParseDriverName(string name, out VkDriverId driver)
    {
        foreach (string candidate in Enum.GetNames<VkDriverId>())
        {
            if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)
                && !candidate.EndsWith(nameof(VkDriverId.MaxEnum), StringComparison.Ordinal))
            {
                driver = Enum.Parse<VkDriverId>(candidate);
                return true;
            }
        }

        driver = default;
        return false;
    }
}

/// <summary>Command-line options of the <c>vulkan-offscreen</c> scenario.</summary>
/// <param name="RequireCpu">Accept only a CPU (software) device, to prove CI ran on lavapipe.</param>
/// <param name="RequireDriver">Accept only a device with this driver ID (for example lavapipe's), or any driver if null.</param>
/// <param name="VulkanLoader">Absolute path of the Vulkan loader to preload, or null to let BRUTAL find one.</param>
/// <param name="InjectValidationError">Record a wrong image layout on purpose, so validation must report it.</param>
internal sealed record SmokeOptions(bool RequireCpu, VkDriverId? RequireDriver, string? VulkanLoader, bool InjectValidationError);

/// <summary>Process exit codes of the smoke harness. CI asserts on these exact values.</summary>
internal enum ExitCode
{
    /// <summary>Everything worked and validation reported nothing.</summary>
    Pass = 0,

    /// <summary>Rendering completed but the read-back pixels were wrong (for overlay-offscreen: didn't match the golden image).</summary>
    PixelMismatch = 1,

    /// <summary>The Khronos validation layer reported at least one error or warning.</summary>
    ValidationMessages = 2,

    /// <summary>
    /// Setup failed: no suitable device, missing layer, wrong loader, or an exception; for graphics-device, also a
    /// warning or error the engine logged outside validation, or a dropped log record.
    /// </summary>
    SetupFailure = 3,

    /// <summary>The world scenario's sums or counts were wrong.</summary>
    WorldMismatch = 4,

    /// <summary>The world scenario's world left native memory allocated after it was disposed.</summary>
    Leak = 5,

    /// <summary>The generated-system-first-run scenario's measured run allocated managed memory.</summary>
    Allocation = 6,

    /// <summary>Bad command line.</summary>
    Usage = 64,
}
