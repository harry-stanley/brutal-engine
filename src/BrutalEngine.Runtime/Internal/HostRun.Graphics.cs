using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Platform;

namespace BrutalEngine.Runtime.Internal;

// The graphics steps of docs/design/runtime.md section 2 (GraphicsBackend, Window, GraphicsDevice) and the GPU teardown
// with the device's leak check and validation count. Each step pushes its undo, so a failure undoes only what completed:
// the swapchain before the device, the device before the window, and the window before the platform.
internal sealed partial class HostRun
{
    // The main window's swapchain, as the leak report names it.
    private const string MainSwapchainName = "Main window";

    /// <summary>The default graphics backend: the Vulkan backend, with the loader it settled for the process.</summary>
    /// <param name="options">The backend's options.</param>
    /// <returns>The backend and its <see cref="VulkanBackend.LoaderPath"/>, or <see cref="VulkanBackend.Create(VulkanBackendOptions)"/>'s failure.</returns>
    internal static Result<(IGraphicsBackend Backend, string? LoaderPath)> CreateVulkanBackend(VulkanBackendOptions options)
    {
        Result<VulkanBackend> created = VulkanBackend.Create(options);
        return created.TryGetValue(out VulkanBackend? backend) ? (backend, backend.LoaderPath) : created.Error;
    }

    // GraphicsBackend: the default backend, before the platform, so the platform loads the loader it chose. The backend
    // holds nothing to dispose, so the step pushes no undo.
    private Result CreateBackend()
    {
        Result<(IGraphicsBackend Backend, string? LoaderPath)> created = _createVulkanBackend(new VulkanBackendOptions
        {
            AppDirectory = AppContext.BaseDirectory,
            Logger = _logger!,
            LoaderPath = _options.Graphics.VulkanLoaderPath,
        });
        if (!created.TryGetValue(out (IGraphicsBackend Backend, string? LoaderPath) backend))
        {
            return created.ToResult();
        }

        (_backend, _loaderPath) = backend;
        return Result.Success;
    }

    // Window: the main window from the options, titled after the application when the title is left at its default.
    private Result CreateMainWindow()
    {
        WindowOptions options = _options.Window;
        if (options.Title == new WindowOptions().Title)
        {
            options = options with { Title = _options.Application };
        }

        Result<IWindow> created = _platform!.CreateWindow(options);
        if (!created.TryGetValue(out IWindow? window))
        {
            return created.ToResult();
        }

        _window = window;
        _facts = _facts.WithWindow(window);
        _undo.Push((HostStep.Teardown, DisposeWindow));
        return Result.Success;
    }

    // Teardown: the main window, unless a GPU timeout abandoned it (the surface rule forbids disposing it under a live
    // device).
    private void DisposeWindow()
    {
        if (!_abandonGpu)
        {
            _window!.Dispose();
        }
    }

    // GraphicsDevice: the device on the engine allocator (made first, so its tracking check runs after the device is
    // disposed), with the main window as its compatible window, then the window's swapchain. The config file's adapter
    // and validation degrade the step instead of failing it (CreateGraphicsDevice, HostRun.Steps.cs). The optional
    // features are the game's, plus timestamp queries for the debug overlay.
    private Result CreateDevice()
    {
        GraphicsSettings settings = _options.Graphics;
        INativeAllocator allocator = EngineAllocator();
        Result<GraphicsDevice> created = CreateGraphicsDevice(new GraphicsDeviceOptions
        {
            Logger = _logger!,
            Allocator = allocator,
            CompatibleWindow = _window,
            Adapter = settings.Adapter,
            Validation = settings.Validation ?? RuntimeFeatures.IsDevelopmentBuild,
            FramesInFlight = settings.FramesInFlight,
            OptionalFeatures = settings.OptionalFeatures | (OverlayRequested ? GraphicsFeatures.TimestampQueries : GraphicsFeatures.None),
            ApplicationName = _options.Application,
        });
        if (!created.TryGetValue(out GraphicsDevice? device))
        {
            return created.ToResult();
        }

        _graphics = device;
        _facts = _facts.WithAdapter(device.Adapter);
        _deviceLoss = new DeviceLossHandler(device);
        _undo.Push((HostStep.Teardown, DisposeDevice));
        Result<SwapchainHandle> swapchain = CreateMainSwapchain(device);
        if (!swapchain.TryGetValue(out _swapchain))
        {
            return swapchain.ToResult();
        }

        _undo.Push((HostStep.Teardown, DestroySwapchain));
        return Result.Success;
    }

    // The main window's swapchain, at the GraphicsDevice step and when the frame loop recreates it.
    private Result<SwapchainHandle> CreateMainSwapchain(GraphicsDevice device) =>
        device.CreateSwapchain(_window!, new SwapchainOptions { PresentMode = _options.Graphics.PresentMode, DebugName = MainSwapchainName });

    // Teardown: the main swapchain, the one the device holds now; none after a failed recreation, and nothing after a GPU
    // timeout (the swapchain is abandoned with the device).
    private void DestroySwapchain()
    {
        if (!_swapchain.IsNull && !_abandonGpu)
        {
            _graphics!.Destroy(_swapchain);
            _swapchain = default;
        }
    }

    // Teardown and LeakCheck: the validation count, then (with the leak check on) the device's leak check, once the
    // swapchain is gone and before the device is disposed; leaks are logged at Error and end the run with exit code 4.
    // After a GPU timeout nothing: the device is abandoned, because disposing it would wait for the hung GPU.
    private void DisposeDevice()
    {
        if (_abandonGpu)
        {
            return;
        }

        GraphicsDevice device = _graphics!;
        GraphicsStatistics statistics = device.Statistics;
        if (statistics.ValidationErrors > 0 || statistics.ValidationWarnings > 0)
        {
            _validationMessages = true;
            _log.Error($"Graphics validation reported {statistics.ValidationErrors} errors and {statistics.ValidationWarnings} warnings.");
        }

        if (LeakCheckOn)
        {
            try
            {
                device.ThrowIfLeaks();
            }
            catch (GpuResourceLeakException leak)
            {
                _leaked = true;
                _log.Error($"The device's leak check found GPU objects still alive at shutdown: {leak.Message}");
            }
        }

        device.Dispose();
    }
}
