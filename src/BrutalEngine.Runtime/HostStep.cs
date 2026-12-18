namespace BrutalEngine.Runtime;

/// <summary>
/// A step of the host's lifecycle, in the order it runs them (docs/design/runtime.md section 2). A
/// <see cref="HostFailure"/> names the step that failed.
/// </summary>
/// <remarks>
/// <para>
/// The values are spaced so later steps fit between existing ones without renumbering: 80 and 90 are reserved for the
/// audio device and the asset database, which will start after <see cref="GraphicsDevice"/> and before
/// <see cref="World"/> and <see cref="Modules"/>. No member has those values yet.
/// </para>
/// <para>Converting a value allocates nothing.</para>
/// </remarks>
public enum HostStep
{
    /// <summary>No step: the default value.</summary>
    None = 0,

    /// <summary>
    /// Before the host starts and before any <see cref="EngineOptions"/> exist: for failures such as a project file that
    /// can't be found or read. The host's own steps never report it.
    /// </summary>
    Project = 5,

    /// <summary>Validates the options and parses the command line. A usage error fails it (exit code 64).</summary>
    Configure = 10,

    /// <summary>Creates the logger with its console and memory sinks.</summary>
    Logging = 20,

    /// <summary>Creates the graphics backend: the Vulkan loader choice and preload. Skipped with no surface.</summary>
    GraphicsBackend = 30,

    /// <summary>Starts the platform.</summary>
    Platform = 40,

    /// <summary>
    /// Finds the user data directory, mounts <c>res://</c> and <c>user://</c>, reads <c>engine.json</c> and attaches the
    /// log file. Degradable: a failure lets the run continue without <c>user://</c>.
    /// </summary>
    UserData = 50,

    /// <summary>Creates the window. Skipped with no surface.</summary>
    Window = 60,

    /// <summary>Creates the graphics device and the window's swapchain. Skipped with no surface.</summary>
    GraphicsDevice = 70,

    /// <summary>Creates the host's world with the engine allocator and the platform's clock.</summary>
    World = 95,

    /// <summary>Configures the game's modules and starts each one in dependency order.</summary>
    Modules = 100,

    /// <summary>Creates the engine splash's resources and shows it.</summary>
    Splash = 110,

    /// <summary>Initialises the game and builds its schedules.</summary>
    GameInitialize = 120,

    /// <summary>The frame loop. A lost device that can't be recovered fails it (exit code 4).</summary>
    Running = 130,

    /// <summary>Shuts the game down.</summary>
    GameShutdown = 140,

    /// <summary>Stops each started module, in reverse start order.</summary>
    ModulesStop = 150,

    /// <summary>Disposes the splash resources, the world, the swapchain, the device, the window and the platform.</summary>
    Teardown = 160,

    /// <summary>Checks the graphics device and the engine allocator for leaks. Leaks fail the run (exit code 4).</summary>
    LeakCheck = 170,
}
