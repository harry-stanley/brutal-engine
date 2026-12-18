# Design: runtime host (`BrutalEngine.Runtime`)

## Purpose

`BrutalEngine.Runtime` is the L5 host from [Architecture 3.2](../03-architecture.md#32-application-host-and-main-loop): it owns `Main`-thread concerns, the start-up and shutdown order, the module registry, the fixed-step frame loop, the BRUTAL splash ([3.23](../03-architecture.md#323-brutal-licence-compliance-features)) and crash reports ([3.5](../03-architecture.md#35-error-handling)). It is a host in the layer map (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:43`), so it may reference the backends: it is where they are chosen ([3.1](../03-architecture.md#31-layering)). The `BrutalEngine` meta-package references it. No binding type appears in its public surface ([architecture tests](architecture-tests.md#rules)).

This note is the API sketch for the Runtime: M1's issues (section 12, all merged) and, from its M2 revision, the default modules and the host steps they need (sections 13 to 19, split in section 19). Signatures are the contract; XML docs, `PublicAPI.Unshipped.txt` entries, argument validation and tests follow the usual rules ([Coding standards](../07-coding-standards.md#public-api-design)). It references, and doesn't redefine, the contracts of the [platform note](platform.md) (windows, events, the clock, message boxes, `WrongThreadException`), the [render interface note](graphics.md) (frames, swapchains, device loss), the [logging note](logging.md) and the [world note](world.md) (`EcsWorld`, schedules).

- Decision (maintainer, 2026-11-26): the M1 public APIs are settled in design notes first. Merging this note approves the Runtime API, and the Runtime code issues are drafted from it.
- Decision (maintainer, 2026-11-26): TestUtilities moves to M1; its headless host lands with Runtime (section 8).
- Decision (maintainer, 2026-11-25): the rotating file log sink writes to an absolute directory the host provides, bypassing the VFS (section 7).
- M2 ([roadmap](../09-roadmap.md#m2-2d-essentials-03)): the Runtime starts the audio device and the asset database and installs Input, Audio and Assets as default modules, and every default can be turned off or replaced. The M2 notes for [input](input.md), [the asset database](assets.md), [the asset pipeline](asset-pipeline.md), [audio](audio.md) and [projects](project.md) each state what they need from the Runtime; section 16 lists every request and where this note answers it. Play inside the editor ([ADR-0020](../adr/0020-editor-before-1-0.md)) makes the engine hostable in M3; section 18 states what M2 must not do so that stays possible.

## 1. Entry points

```csharp
namespace BrutalEngine.Runtime;

public interface IGame
{
    void ConfigureModules(ModuleRegistry modules);   // at the Modules step, before any module starts
    Result Initialize(EngineContext context);        // after the splash: systems, entities, first loads
    void Shutdown(EngineContext context);            // after the last frame, before modules stop
}

public abstract class Game : IGame, IConfigureEngine // no-op virtual defaults; Initialize returns Result.Success; Configure: the identity (project note)
{
    public virtual void ConfigureModules(ModuleRegistry modules);
    public virtual Result Initialize(EngineContext context);
    public virtual void Shutdown(EngineContext context);
}

public static class GameHost
{
    public static int Run<TGame>(EngineOptions options) where TGame : IGame, new();   // (int)Execute(...).ExitCode
    public static HostRunResult Execute<TGame>(EngineOptions options) where TGame : IGame, new();
    public static HostRunResult Execute(IGame game, EngineOptions options);
}
```

A game's `Main` is one line: `return GameHost.Run<MyGame>(new EngineOptions { Organization = "Acme", Application = "Rocket", CommandLine = args });`.

- **Why `GameHost` and not `BrutalEngine.Run`** (docs/03, [Architecture 3.2](../03-architecture.md#32-application-host-and-main-loop)): a type named `BrutalEngine` in `BrutalEngine.Runtime` hides the root namespace for every file in that namespace, so `BrutalEngine.Core.Logger` there fails with CS0426 ("The type name 'Core' does not exist in the type 'BrutalEngine'"; observed with a scratch compile on .NET SDK 10.0.404). It is the same kind of clash that named `EcsWorld` in the world note.
- `Run` and `Execute` throw only for misuse found before anything starts: null or invalid options (`ArgumentException`), or a second host with the default SDL platform already running in the process (`InvalidOperationException`; SDL allows one platform per process, [platform note section 1](platform.md#the-platform-root)). `GameHost` counts those runs in a `static int`, which the static-state rule allows. Everything after that, including exceptions from game code, ends in a `HostRunResult`.
- `Execute` is the same code path with the detail tests need. The headless host (section 8) returns it too.

```csharp
public sealed record EngineOptions
{
    public required string Organization { get; init; }         // PlatformOptions rules: [A-Za-z0-9 ._-]{1,64}
    public required string Application { get; init; }          // same rule; also the default window title
    public string? ApplicationVersion { get; init; }           // null: the entry assembly's (GameProject sets the game's, section 16)
    public IReadOnlyList<string> CommandLine { get; init; } = []; // the arguments the engine parses (below)
    public HeadlessMode Headless { get; init; }                // platform note section 3
    public int? FrameLimit { get; init; }                      // exit after this many frames; null: run until asked
    public string? UserDataDirectory { get; init; }            // fully qualified; replaces SDL_GetPrefPath
    public string? ContentDirectory { get; init; }             // fully qualified res:// root; null: IPlatform.BaseDirectory
    public WindowOptions Window { get; init; } = new();        // platform note; Title defaults to Application
    public GraphicsSettings Graphics { get; init; } = new();
    public FrameLoopOptions Loop { get; init; } = new();       // section 4
    public WorldOptions World { get; init; } = new();          // world note; the host sets Allocator and Clock
    public SplashOptions Splash { get; init; } = new();        // section 5
    public LoggingOptions Logging { get; init; } = new();      // section 7
    public CrashReportOptions CrashReports { get; init; } = new(); // section 6
    public bool DebugOverlay { get; init; } = true;            // section 9: development builds only
    public InputModuleOptions? Input { get; init; } = new();   // section 14: null removes the default Input module
    public AudioModuleOptions Audio { get; init; } = new();    // sections 14 and 15
    public AssetsModuleOptions? Assets { get; init; } = new(); // section 14: null turns the default database off
    public Func<Logger, string, IAssetImporter?>? AssetImporterFactory { get; init; }   // section 15: development builds
    public bool? LeakCheck { get; init; }                      // null: development builds only (section 2)
    public INativeAllocator? Allocator { get; init; }          // null: a HeapAllocator. Not owned; tracked when LeakCheck
    public HostBackends Backends { get; init; } = new();
}

public sealed record GraphicsSettings
{
    public AdapterSelection Adapter { get; init; } = AdapterSelection.Auto;   // graphics note section 2
    public bool? Validation { get; init; }                     // null: development builds only
    public PresentMode PresentMode { get; init; } = PresentMode.Fifo;
    public int FramesInFlight { get; init; } = 2;              // 1..3
    public string? VulkanLoaderPath { get; init; }             // fully qualified; see "Backends" below
    public GraphicsFeatures OptionalFeatures { get; init; }    // None; see "Optional features" below
}

public sealed record HostBackends                              // backends are chosen here (Architecture 3.1)
{
    public Func<PlatformOptions, Result<IPlatform>>? CreatePlatform { get; init; } // null: SDL3
    public IGraphicsBackend? Graphics { get; init; }           // null: Vulkan
    public Func<string, string, bool>? ShowFatalError { get; init; } // title, message -> false if no box could be shown
    public Func<Logger, Result<IAudioBackend>>? CreateAudioBackend { get; init; }            // null: SDL3 (section 15)
    public Func<AudioEngineOptions, Result<IAudioEngine>>? CreateAudioEngine { get; init; }  // null: AudioEngine.Create
}
```

"Fully qualified" means `Path.IsPathFullyQualified` is true, as the Vulkan backend note requires for its paths: on Windows, `\x` and `C:x` are rooted but not fully qualified. Any other path throws `ArgumentException` (from code) or is a usage error (from the command line).

**Present mode.** `Graphics.PresentMode` must be a `PresentMode` member, or `Run` throws `ArgumentOutOfRangeException` naming `EngineOptions.Graphics.PresentMode` before anything starts; a member the surface doesn't offer is not an options error, and the swapchain falls back to `Fifo` ([graphics note section 3](graphics.md#3-swapchains)).

**Backends.** M1 has one backend of each kind, so a game never names one; `HostBackends` exists for the headless host and for servers. M2 adds the audio backend and engine factories (section 15); section 17 says which backend interfaces are extension points and what they promise. With the defaults, the host first calls `VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger, LoaderPath = Graphics.VulkanLoaderPath })`, the factory of the Vulkan backend note, `docs/design/graphics-vulkan.md` (#79, section "The backend's public surface"). `AppContext.BaseDirectory` is used because `IPlatform.BaseDirectory` doesn't exist yet at that step. The host passes the result's `LoaderPath` (the preloaded loader's absolute path, or null for the system loader) unchanged to `SdlPlatform.Create` as `SdlPlatformOptions.VulkanLibraryPath`, so SDL and BRUTAL load one library (`docs/design/platform.md:586`). A custom `CreatePlatform` gets no loader path. Under `HeadlessMode.NoSurface` no graphics backend is created at all, as #79 allows for a host without graphics.

**Optional features.** `Graphics.OptionalFeatures` is what the game asks the device for, beyond what the engine needs. The host passes it to `GraphicsDeviceOptions.OptionalFeatures`, ORed with `TimestampQueries` when it installs the debug overlay (section 9), so the game's request and the overlay's combine and neither replaces the other. As for any optional feature (`docs/design/graphics.md`, section 2), one the adapter lacks is simply not enabled and never fails the run; the game reads what the device has from `context.Graphics.Capabilities.Features` (`EngineContext.Graphics`, `GraphicsDevice.Capabilities`). A flag that isn't a `GraphicsFeatures` member is invalid options: `Run` throws `ArgumentOutOfRangeException` naming `EngineOptions.Graphics.OptionalFeatures`, before anything starts. Timestamps cost a query pair per labelled pass, so a game asks for them only when it reads pass times, as SpriteStress does in benchmark mode.

**Command line.** `CommandLine` holds the arguments the game wants the engine to read; a game that has its own options removes them first. Each engine option may appear once. An option that takes a value takes the next argument as that value, whatever it is: `--frames --validation` gives `--frames` the bad value `--validation`. Numbers are ASCII digits with no sign or whitespace. Names match exactly (ordinal), and enum-like values match one listed token, never `Enum.TryParse`. The usage errors are an unknown option, a repeated one, an option with no value (it is the last argument), a bad value, and `--headless` with `--no-graphics` (they choose different modes). The first argument that breaks a rule is the error: the host writes one line naming that argument, then the usage text, to standard error and returns exit code 64 before anything starts.

| Option | Sets | Notes |
|--------|------|-------|
| `--headless` | `Headless = Offscreen` | HelloWindow's flag (`samples/HelloWindow/HelloWindowOptions.cs:13-25` at `2cf5dfc`) |
| `--no-graphics` | `Headless = NoSurface` | servers and simulation tests: no window, no device, no splash |
| `--frames <n>` | `FrameLimit` | `n` from 1 to `int.MaxValue` |
| `--size <w>x<h>` | `Window.ContentSize` | content units, each side 1 to 16384 |
| `--gpu <selection>` | `Graphics.Adapter` | `AdapterSelection.TryParse` (`docs/design/graphics.md:140`) |
| `--validation` | `Graphics.Validation = true` | |
| `--vulkan-loader <path>` | `Graphics.VulkanLoaderPath` | fully qualified |
| `--log-level <level>` | `Logging.MinimumLevel` | `trace`, `debug`, `information`, `warning`, `error`, `critical`. Wins over `LoggingOptions.MinimumLevel` from code |
| `--user-data <dir>` | `UserDataDirectory` | fully qualified; CI and portable installs |

HelloWindow's test-only flags (`--exercise-resize`, `--require-cpu`, `--require-driver`, `--inject-validation-error`) stay in the sample, which maps what it can onto these when it is rewritten (S1).

**Config file.** After the platform starts, the host reads `user://engine.json` if it exists: one JSON object of dotted keys with string or boolean values, read with `Utf8JsonReader` (no reflection, NativeAOT-safe). Keys: `window.size` (`"1280x720"`), `window.mode` (`"windowed"` or `"borderless"`), `graphics.adapter`, `graphics.presentMode` (`"fifo"`, `"fifo-relaxed"`, `"mailbox"`, `"immediate"`), `graphics.validation`, `log.level`. **Precedence:** `EngineOptions` from code, then the file, then the command line. Under `GameProject`, code is itself ordered: the project file, then the game type's `IConfigureEngine.Configure` hook, then the `configure` argument ([project note, precedence](project.md#precedence-engineoptions-and-enginejson)). The file belongs to the player, so a bad file never stops the game: an unreadable file, invalid JSON, an unknown key or a bad value is logged as a `Warning` and that key (or the whole file) is ignored. Two keys are valid but can still fail later, and degrade instead: a `graphics.adapter` from the file that matches no suitable adapter (checked with `GraphicsDevice.EnumerateAdapters` before `Create`) is replaced by `AdapterSelection.Auto`, and a `graphics.validation: true` from the file whose `Create` fails with `Unavailable` is retried once without validation. Each logs a `Warning` and is recorded as a degradation of the `GraphicsDevice` step. The same values from code or the command line stay fatal, as the graphics note requires (`docs/design/graphics.md:140`: an override never falls back silently). Options that act before the platform exists (`Headless`, `UserDataDirectory`, the loader path) are code and command line only.

**Exit codes.** The same numbers as HelloWindow (`samples/HelloWindow/ExitCode.cs:7-19` at `2cf5dfc`), so its CI checks survive the rewrite, plus one for crashes:

```csharp
public enum HostExitCode
{
    Success = 0,
    ValidationMessages = 2,   // Graphics validation was on and reported an error or warning
    StartupFailed = 3,        // a fatal start-up step failed (section 2)
    RuntimeFailure = 4,       // a fatal failure after start-up (device recovery failed), or leaks found
    Usage = 64,               // bad command line (sysexits EX_USAGE)
    Crashed = 70,             // unhandled exception, crash report written (sysexits EX_SOFTWARE)
}

public sealed record HostRunResult
{
    public required HostExitCode ExitCode { get; init; }
    public HostFailure? Failure { get; init; }                 // the fatal error, if any
    public Exception? CrashException { get; init; }
    public string? CrashReportPath { get; init; }               // null: no crash, reports disabled, or the write failed
    public long FramesRun { get; init; }
    public long SteadyStateAllocatedBytes { get; init; }       // section 4
    public long SteadyStateFrames { get; init; }
    public IReadOnlyList<HostFailure> Degradations { get; init; } = [];
}

public readonly record struct HostFailure(HostStep Step, EngineError Error);
```

`ValidationMessages` replaces a `Success` only: a run that already failed keeps its code. The leak check is applied after it, so a run with validation messages and leaks exits 4: a leak wins.

## 2. Lifecycle

The order follows docs/03 ([Architecture 3.2](../03-architecture.md#lifecycle)). Each step that can fail expectedly reports an `EngineError` ([errors](errors.md)) wrapped in a `HostFailure` naming the step:

```csharp
public enum HostStep
{
    None = 0,
    Project = 5,                                   // GameProject's own steps, before the host starts (section 16)
    Configure = 10, Logging = 20, GraphicsBackend = 30, Platform = 40, UserData = 50, Window = 60,
    GraphicsDevice = 70,
    Audio = 80, AssetDatabase = 90,                // section 15
    World = 95,
    Modules = 100, Splash = 110, GameInitialize = 120, Running = 130,
    GameShutdown = 140, ModulesStop = 150, Teardown = 160, LeakCheck = 170,
}
```

| Step | Does | Failure | Class |
|------|------|---------|-------|
| `Project` | `GameProject` only, before `GameHost.Execute`: its arguments, the project file and `engineVersion` (section 16) | usage error (exit 64), a project file that can't be used (exit 3) | fatal |
| `Configure` | Validate options, parse the command line | Usage error (exit 64) | fatal |
| `Logging` | Logger with console and memory sinks (section 7) | none (misuse only) | |
| `GraphicsBackend` | `VulkanBackend.Create`: loader choice and preload (skipped for `NoSurface`) | "Vulkan loader missing", a loader BRUTAL didn't bind (`Unavailable`); `setenv` failed (`Native`) | fatal |
| `Platform` | `SdlPlatform.Create` with the loader path and `PlatformOptions.Logger` | No video driver, headless mode unavailable (`Unsupported`, `Native`) | fatal |
| `UserData` | `GetUserDataDirectory`, mount `res://` and `user://`, read `engine.json`, attach the log file | `Io` | **degradable**: a fallback directory (section 7), no `user://` mount |
| `Window` | `CreateWindow(Window)` (skipped for `NoSurface`) | `Native`, `Unsupported`, `NotFound` | fatal |
| `GraphicsDevice` | `GraphicsDevice.Create` with the window as `CompatibleWindow`, then `CreateSwapchain` | "No Vulkan 1.3 GPU found" (`Unsupported`), validation layer missing (`Unavailable`) | fatal (degradable only for `engine.json` values, section 1) |
| `Audio` | The audio backend and `AudioEngine`, or a silent engine (section 15) | a backend that fails, an engine whose device didn't open (`Unavailable`, `Native`) | **degradable**: "continuing without audio", a silent engine |
| `AssetDatabase` | Create or borrow the asset database, its importer, loaders and pack (section 15); skipped when `Assets` is null | `AssetDatabase.Create`'s error, a pack that won't open or mount (`InvalidData`, `Io`) | fatal |
| `World` | `new EcsWorld(World with { Allocator, Clock })`: the engine allocator and `IPlatform.Clock` | misuse only | |
| `Modules` | `IGame.ConfigureModules`, then start every module in dependency order (section 3) | the module's `Result` | per module |
| `Splash` | Decode the logos, create the splash's GPU resources (section 5) | `Unsupported`, `OutOfMemory` | fatal (a licence duty is never skipped silently, `samples/HelloWindow/HelloWindowApp.cs:280-284` at `2cf5dfc`) |
| `GameInitialize` | `IGame.Initialize` (after the splash frames, section 4), then `Build()` on `FixedUpdate`, `Update` and `PostUpdate` | the game's `Result`; a `Build` error is misuse (a crash) | fatal |
| `Running` | The frame loop | device lost and `Recover()` failed (`docs/design/graphics.md:750`), or a `TimedOut` loss (section 4) | fatal: exit 4 |
| `GameShutdown`, `ModulesStop` | `IGame.Shutdown`, then each started module's `Stop` in reverse start order | a module's `Stop` exception is logged at `Error` and the next module still stops (section 3); an `IGame.Shutdown` exception ends the run as a crash (section 6) | |
| `Teardown` | Splash resources, the world (`EcsWorld.Dispose`), the asset database it created (then that database's importer and pack), the audio engine and the backend it created, the swapchain, the device, the window, the platform, in that order | none | |
| `LeakCheck` | `GraphicsDevice.ThrowIfLeaks()` after the swapchain is destroyed and before the device's `Dispose`; `TrackingAllocator.ThrowIfLeaks()` once everything given the wrapper is disposed: after the device, or without a surface right after the audio engine and its backend, the last holders from M2 (the "Leak check" bullet below) | leaks: logged at `Error`, exit 4 | when `LeakCheck` |

- **Fatal vs degradable** follows docs/03: "Audio is degradable. Graphics is fatal." ([Architecture 3.2](../03-architecture.md#lifecycle)). A fatal failure is logged at `Critical`, shown in a message box with its user-facing message (the rule below), and ends the run with exit 3 before `Running`, or 4 from it. The code follows the phase, not the step: a `Running` failure during the splash (a failed `Recover()` or swapchain recreation) exits 3, because the game hasn't started. A degradable failure is logged at `Warning`, recorded in `EngineContext.Degradations`, and the run continues without that service.
- **Which message box.** No box when the platform is headless, when the `CI` environment variable is set, or (for crashes) when `CrashReportOptions.ShowMessageBox` is false. Otherwise a live platform, default or custom, always gets `IPlatform.ShowMessageBox` with `MessageBoxKind.Error`. When there is no live platform (it never started, or it is already disposed), the host calls `HostBackends.ShowFatalError` if set; if it is null and the default SDL platform was requested, `SdlPlatform.TryShowFatalError` (`docs/design/platform.md:575`); with a custom platform and no `ShowFatalError`, nothing. The headless host sets `ShowFatalError` to its recorder, so tests never open a real dialog. `ShowFatalError` returns false when it showed no box, as `TryShowFatalError` does, and shouldn't throw; the host treats a throw like false. A box that fails is logged and ignored.
- **Partial teardown.** A failure at any step undoes exactly the steps that completed, in reverse: modules that started are stopped, the world is disposed, the device is disposed before the window and the window before the platform (the surface rule of `docs/design/platform.md`, [section 4](platform.md#4-vulkan-surface-source)), and the logger last; a remounted `res://` is restored before the pack it serves is disposed (step 90's undo, section 15). A step that never ran is never undone. After a `TimedOut` device loss the GPU steps are abandoned instead of undone (section 4).
- **Steps 80 and 90** (section 15, from M2; M1 reserved their values) start the audio engine and the asset database between `GraphicsDevice` and `World`, in the docs/03 order, so their services are ready before any module starts. Audio is degradable ("continuing without audio"), the asset database fatal. `Project` (5) is used only by `GameProject`, for failures before it calls the host (section 16); `HostStep` keeps its spaced values for later steps.
- **`NoSurface` runs** skip `GraphicsBackend`, `Window`, `GraphicsDevice` and the splash; the loop simulates without rendering.
- **The world is the host's.** It is created at `World`, before any module starts, so modules and the game can register systems into it, and disposed in `Teardown` after every module has stopped and before the leak check. Its allocator is the engine allocator (tracked when the leak check is on); its clock is the platform's.
- **Leak check** is on in development builds (section 9's switch) unless `LeakCheck` says otherwise. The host then wraps the engine allocator in a `TrackingAllocator`, created by the first step that needs it: `GraphicsDevice`, or `Audio` under `NoSurface` (`World` before M2). That step pushes the check's undo before its own, so the device's memory is tracked too and the check runs after the device (and the world) are disposed. The graphics device's own leak report covers GPU objects (`docs/design/graphics.md`, [section 13](graphics.md#13-errors-and-diagnostics)).

```csharp
public sealed class EngineContext       // given to the game and to every module; main thread only (section 10)
{
    public EngineOptions Options { get; }            // after the command line and engine.json were applied
    public Logger Logger { get; }
    public IPlatform Platform { get; }
    public IWindow? Window { get; }                  // null for NoSurface
    public GraphicsDevice? Graphics { get; }         // null for NoSurface
    public SwapchainHandle Swapchain { get; }        // the window's; null handle for NoSurface
    public EcsWorld World { get; }
    public VirtualFileSystem Files { get; }          // res:// always; user:// unless UserData degraded
    public ModuleRegistry Modules { get; }
    public IAudioEngine Audio { get; }               // section 15: never null; silent when degraded or asked to be
    public AssetDatabase? Assets { get; }            // section 15: null when EngineOptions.Assets is null
    public InputService? Input { get; }              // section 13: null without the default Input module, or before it starts
    public InputCapture InputCapture { get; }        // section 13: the overlay's capture of this frame's batch, else None
    public FixedStepClock FrameClock { get; }        // section 4: step counts, spiral counter
    public MemoryLogSink LogTail { get; }            // section 7
    public HostPhase Phase { get; }
    public IReadOnlyList<HostFailure> Degradations { get; }
    public void RequestExit();                       // any thread: the loop ends after the current frame
    public void MarkFrameNonSteady();                // this frame did load-time work: leave it out of the measurement
}

public enum HostPhase { Starting = 0, Splash, Running, ShuttingDown }
```

## 3. Module registry

A module is an engine or game service with a start and a stop, started after the core services and stopped before them. Platform, graphics and the world aren't modules: their order is fixed by the lifecycle above, and modules depend on them implicitly.

```csharp
public interface IEngineModule
{
    ModuleInfo Info { get; }                 // read once, when the module is added
    Result Start(EngineContext context);     // main thread; may allocate; failure: Info.OnStartFailure
    void Stop(EngineContext context);        // reverse start order; must not throw (exceptions are logged)
}

public sealed record ModuleInfo
{
    public required string Name { get; init; }                 // [A-Za-z0-9._-]{1,64}, unique
    public IReadOnlyList<string> DependsOn { get; init; } = [];  // names of modules that must start first
    public ModuleFailurePolicy OnStartFailure { get; init; } = ModuleFailurePolicy.Fatal;
}

public enum ModuleFailurePolicy { Fatal = 0, Degradable }

public interface IFrameModule                // optional; the frame loop calls these in start order (section 4)
{
    void BeginFrame(in FrameContext frame);  // after the event pump: e.g. input snapshots
    void Extract(in FrameContext frame);     // the only phase that reads the world for rendering
    void Prepare(in FrameContext frame);
    void Record(in FrameContext frame, CommandList commands, in RenderTarget target);
    void EndFrame(in FrameContext frame);    // after submit: e.g. completing asynchronous loads
}

public abstract class EngineModule : IEngineModule, IFrameModule   // virtual no-ops; Start returns Success
{
    protected EngineModule(ModuleInfo info);
    public ModuleInfo Info { get; }
    public virtual Result Start(EngineContext context);
    public virtual void Stop(EngineContext context);
    public virtual void BeginFrame(in FrameContext frame);
    public virtual void Extract(in FrameContext frame);
    public virtual void Prepare(in FrameContext frame);
    public virtual void Record(in FrameContext frame, CommandList commands, in RenderTarget target);
    public virtual void EndFrame(in FrameContext frame);
}

public sealed class ModuleRegistry
{
    public void Add(IEngineModule module);           // inside IGame.ConfigureModules only
    public T Get<T>() where T : class, IEngineModule; // InvalidOperationException if absent or not started
    public bool TryGet<T>([NotNullWhen(true)] out T? module) where T : class, IEngineModule;
    public IReadOnlyList<ModuleStatus> Statuses { get; }   // in start order once started
}

public readonly record struct ModuleStatus(string Name, ModuleState State, EngineError? Error);
public enum ModuleState { Registered = 0, Started, Degraded, Stopped }
```

- **Registration** happens at the `Modules` step: the host adds its own modules first (the debug overlay, section 9, then the default modules `Assets`, `Audio` and `Input`, section 13), then calls `IGame.ConfigureModules`. `Add` at any other time throws `InvalidOperationException`; a null module, or an invalid or duplicate name, throws `ArgumentException`.
- **Order.** At the `Modules` step the registry sorts topologically by `DependsOn`; ties keep registration order, so the order is deterministic, as for world schedules. An unknown dependency name or a cycle is misuse: `InvalidOperationException` naming it, thrown before any module starts (it ends the run as a crash, section 6, because it is a bug in the game or engine, not a runtime condition).
- **Start failure.** A `Fatal` module's failed `Result` stops start-up with a partial teardown: the modules already started are stopped in reverse, then the core services (section 2), and the run exits 3. A `Degradable` module's failure marks it `Degraded` and logs a `Warning`; every module that depends on it, directly or not, isn't started either and is marked `Degraded` (or fails start-up, if it is itself `Fatal`). An exception from `Start` is a crash, not a failed result.
- **Stop** runs in reverse start order, only for `Started` modules, after `IGame.Shutdown`. An exception is logged at `Error` with the module name, and the next module still stops.
- **Frame hooks** are called on every started module that implements `IFrameModule`, in start order. The registry keeps them in an array built at the `Modules` step, so calling them allocates nothing. The exceptions are `Record` for the debug overlay, which the host calls after every other module so the overlay draws on top, and `EndFrame` for the default Audio module, which the host calls after every other module's so sounds started in any module's `EndFrame` reach the mixer in the same frame (section 13).
- **Backends are not modules.** Platform, graphics and audio backends are chosen by `HostBackends` and created in their fixed steps; the meta-package `BrutalEngine` brings the defaults.

## 4. The frame loop

### The fixed-step clock

The loop's time-keeping is a pure type with no platform or GPU dependency, so it is unit- and property-tested in isolation (R2):

```csharp
public sealed record FrameLoopOptions
{
    public int FixedUpdateRate { get; init; } = 60;                                // steps per second, 1..1000
    public TimeSpan MaxFrameDelta { get; init; } = TimeSpan.FromMilliseconds(250);  // one step .. 1 s
}

public sealed class FixedStepClock
{
    public FixedStepClock(FrameLoopOptions options, long timestampFrequency, long startTimestamp);
    public FrameTiming Advance(long timestamp);   // once per frame: measures from the baseline, then moves it
    public void Rebase(long timestamp);           // new baseline, accumulator cleared: resume without catching up
    public TimeSpan FixedDelta { get; }           // 1 / FixedUpdateRate, rounded to 100 ns
    public long FrameCount { get; }
    public long StepCount { get; }
    public long SpiralCount { get; }              // frames whose delta hit MaxFrameDelta
}

public readonly record struct FrameTiming(int Steps, float Alpha, TimeSpan Delta, bool Clamped);
```

- **State:** a `baseline` timestamp (`startTimestamp` at construction) and an `accumulator`, both `long`. The accumulator counts timestamp ticks multiplied by the rate, so one fixed step is exactly `timestampFrequency` units and 60 steps per second need no rounded 1/60 s. `maxTicks = MaxFrameDelta` in timestamp ticks, rounded down.
- **`Advance(t)`**, exactly: `elapsed = t - baseline`; `baseline = t`; `Clamped = elapsed > maxTicks`; `used = min(elapsed, maxTicks)`; `accumulator += used * FixedUpdateRate`; `Steps = accumulator / timestampFrequency` (integer division); `accumulator -= Steps * timestampFrequency` (the remainder is kept for the next frame); `Alpha = accumulator / timestampFrequency` as a `float` in `[0, 1)`, the interpolation factor between the last two fixed states (docs/03, [Architecture 3.2](../03-architecture.md#frame-loop-fixed-step-simulation-variable-rate-rendering)); `Delta = used` as a `TimeSpan`. `FrameCount` grows by 1, `StepCount` by `Steps`, and `SpiralCount` by 1 when `Clamped`. There is no special first call: an `Advance` at the baseline's own timestamp returns 0 steps because no time has passed.
- **`Rebase(t)`** sets `baseline = t` and `accumulator = 0`, and changes no counter. The time before `t` is never simulated, and the next `Advance` measures from `t`.
- **The property R2 tests:** over the `Advance` calls since construction or the last `Rebase`, with `used_i` as above, `StepCount` grew by exactly `floor(sum(used_i) * FixedUpdateRate / timestampFrequency)` and the accumulator holds the remainder, `sum(used_i) * FixedUpdateRate mod timestampFrequency`. So steps never drift, however the time is split into frames.
- **Spiral-of-death protection:** clamping each frame's delta to `MaxFrameDelta` before it is accumulated caps one frame at exactly `floor((maxTicks * rate + frequency - 1) / frequency)` steps, because the accumulator holds less than one step before the frame adds at most `maxTicks * rate`: 15 at the defaults. `SpiralCount`, the number of clamped frames, is what the overlay shows ([Architecture 3.2](../03-architecture.md#frame-loop-fixed-step-simulation-variable-rate-rendering)).
- **Misuse:** a `t` before the baseline throws `ArgumentOutOfRangeException` (from `Advance` and `Rebase`); options outside the ranges above (including `MaxFrameDelta` shorter than one step, `maxTicks * rate < timestampFrequency`) and a non-positive frequency throw from the constructor, which also rejects values for which `maxTicks * rate + timestampFrequency` would overflow a `long`.
- **Injected clock:** the host reads `IPlatform.Clock.GetTimestamp()` (the BCL `TimeProvider`, [platform note section 7](platform.md#7-clock)), so tests drive the whole loop with scripted timestamps.
- Not thread-safe (the loop owns it); `Advance` and `Rebase` allocate nothing.

### One frame

```text
while not exit requested and FrameLimit not reached:
    platform.PumpEvents()                                  # main thread
    QuitRequested, or WindowCloseRequested for the main window -> request exit
    if phase == Splash: a press ends the current logo; if the splash is complete: phase transition (below)
    if the main window is minimised (State has Minimized, or a side of PixelSize is zero):
        modules.BeginFrame; modules.EndFrame               # the batch reaches the modules; not a frame
        platform.WaitForEvents(1 s) unless exit requested; frameClock.Rebase(now); continue
    if graphics and no swapchain: create it                # cancelled while minimised; a failure is fatal
    timing = frameClock.Advance(platform.Clock.GetTimestamp())
    modules.BeginFrame
    if phase == Running:
        repeat timing.Steps: input?.BeginFixedStep(); world.RunSchedule(FixedUpdate, frameClock.FixedDelta)   # section 13
        world.RunSchedule(Update, timing.Delta)
        world.RunSchedule(PostUpdate, timing.Delta)        # the transform system (world note)
    if graphics:
        graphics.BeginFrame(out commands)                  # DeviceLost: see below
        if phase == Running: modules.Extract(alpha); modules.Prepare
        status = commands.AcquireSwapchainImage(swapchain, out image)   # after Prepare: only Record needs it
        if phase == Splash: splash.Record(commands, image) else modules.Record(commands, image)
        if phase == Running: overlay.Record (development builds; never over the splash)
        graphics.SubmitFrame(commands)
    else:
        platform.WaitForEvents(rest of the fixed step at the frame's timestamp, rounded up,
                               less the frame's own elapsed time, at least 0)   # NoSurface pacing
    modules.EndFrame                                       # the default Audio module's last (section 3)
    if graphics.IsLost: Recover(), or end the run          # Device loss, below
```

- **Phases.** The loop starts in `Splash`: events are pumped and frames presented, but no schedule runs and no module renders, because the game isn't initialised. The host rebases the frame clock just before the first loop frame, so set-up time isn't in the first `Delta`. When the splash completes (section 5), the host calls `IGame.Initialize` between two frames, builds the three schedules (so no `Build` allocates inside a measured frame), rebases the clock (initialisation time is not simulated), and switches to `Running`. A run without a splash (`NoSurface`, or the splash disabled) goes straight to `Running`.
- **Schedules.** `FixedUpdate` runs `Steps` times with the fixed delta, then `Update` and `PostUpdate` once with the frame's delta (`EcsWorld.RunSchedule(ScheduleLabel, TimeSpan)`, [world note section 7](world.md#7-schedules)). docs/03's pseudo-code has no `PostUpdate`; it runs here because the world note pins its transform system there.
- **Extract, prepare, record** are separate module phases from day one ([Architecture 3.2](../03-architecture.md#frame-loop-fixed-step-simulation-variable-rate-rendering)); `Extract` is the only one that reads the world, so rendering can move to its own thread later without API changes.

```csharp
public readonly struct FrameContext
{
    public long FrameNumber { get; }          // frames run so far
    public FrameTiming Timing { get; }        // Alpha for interpolation
    public HostPhase Phase { get; }
    public EngineContext Engine { get; }
}

public readonly record struct RenderTarget(AcquireStatus Status, SwapchainImage Image); // Image valid when Status is Acquired or Recreated
```

- **Swapchain results** (`AcquireStatus`, [graphics note section 3](graphics.md#3-swapchains)): `Recreated` reaches modules through `RenderTarget.Status` so they resize their targets; `Minimised` and `Skipped` have no image but the frame is still submitted, because a frame always completes (`docs/design/graphics.md:289`); `SurfaceLost` makes the host destroy and recreate the swapchain after `SubmitFrame` (`EngineContext.Swapchain` then holds the new handle); if that `CreateSwapchain` fails, the failure is fatal: the run ends after that frame through the fatal path with `HostFailure(Running, error)`, logged at `Critical`, exit 4, and the teardown has no swapchain to destroy. The one exception is `Cancelled` while the main window is minimised (the device refuses a swapchain for a minimised window or one with a zero side): the run continues without a swapchain (`EngineContext.Swapchain` is null) into the minimised wait below, and the host creates the swapchain again, with the same options, once the window is restored and before the next frame begins; a failure then, whatever its kind, is fatal the same way, before any frame begins; `DeviceLost` is handled below. A frame is **presented** when its acquire returned `Acquired` or `Recreated` and its `SubmitFrame` returned `Ready`; only presented frames count for the splash (section 5).
- **Device loss.** When `BeginFrame`, `AcquireSwapchainImage` or `SubmitFrame` reports `DeviceLost`, the host finishes the frame (encoder calls in a lost frame are no-ops, and a lost surface isn't recreated on a lost device) and reads the `DeviceLost` event's `TimedOut` (`docs/design/graphics.md:757`), which it remembers from the event. It checks `GraphicsDevice.IsLost` after every frame's `EndFrame`, so a loss that a creation or write in a module's hook detected is handled the same way.
  - **A reported loss** (`TimedOut` false): the host calls `GraphicsDevice.Recover()` before the next frame. Owners (the overlay, game renderers, and the splash once it exists) recreate their resources through `IGpuResourceOwner` ([graphics note section 12](graphics.md#12-device-lost)). If recovery fails, the host writes a crash report with the error in place of an exception (section 6), ends the run through the fatal path with `HostFailure(Running, error)` (`Critical` line, message box), shuts down normally and exits 4. That shutdown is safe on a device the driver reported lost: `vkDeviceWaitIdle` returns `VK_ERROR_DEVICE_LOST` instead of waiting, and the backend ignores it and destroys its objects (`docs/design/graphics-vulkan.md`, #79, sections 5 and 12).
  - **A hung GPU** (`TimedOut` true, a fence wait ran out of `GpuTimeout`): no `Recover()`, because it disposes the old device, and no normal device disposal either. Only fence waits are bounded by `GpuTimeout` (`docs/design/graphics.md:113`); `GraphicsDevice.Dispose` waits for idle (`docs/design/graphics.md:80`) and the backend's `Dispose` calls `vkDeviceWaitIdle`, which has no timeout (#79, section 5), so on a hung GPU either could block forever. The host writes the crash report and ends the run through the fatal path with a `Timeout` error naming the call that detected the loss, with its native code (`HostFailure(Running, error)`, `Critical` line, message box). It runs `IGame.Shutdown` and the modules' `Stop`, disposes the world (it holds no GPU object), the asset database it created and the audio engine and backend (section 15 says why that is safe), then **abandons** the swapchain, the device, the window and the platform on purpose (the surface rule forbids disposing the window under a live device; the splash's resources join them once the splash exists), logs at `Error` that it did, once, and exits 4. Process exit reclaims them. `Stop` and `Shutdown` see `GraphicsDevice.IsLost` true (`docs/design/graphics.md:747`); calls that queue work, such as `Destroy` (which only queues the native object, `docs/design/graphics.md:66`), stay valid, but nothing may wait on the device (`WaitIdle`, `Dispose`, `Recover`). The leak check is skipped for the device and limited to the world's allocations (the abandoned device's unmanaged blocks would be reported as false leaks): with the leak check on, the world's allocator is a second tracking wrapper over the engine allocator's, and only that one is checked. Neither note specifies this; it is the host's rule.
  - **The report** of either failure goes into `<user data>/crashes/crash-<yyyyMMdd-HHmmss>-<run id>.txt` (section 6's name; the run id is a new GUID's 32 hex digits) with `System.IO`, and its path into `HostRunResult.CrashReportPath`. Retention and the fallback directory (section 7, which section 6 refers to) come with the crash boundary, so without a user data directory, or when the write fails, the run has no report, `CrashReportPath` is null, and the reason is logged at `Error`.
- **Minimised windows.** Only the main window pauses the loop (a game's other windows never do, and a run without a surface has no main window). While its `State` has `Minimized` or a side of its `PixelSize` is zero, each pump is followed by the frame modules' `BeginFrame` and then `EndFrame`, so every pumped batch reaches them while it is valid (until the next pump) and each module's per-frame begin and end stay paired. Their `FrameContext` has the number of the next frame to run, the default `FrameTiming` and the current phase. No schedule runs, no `Extract`, `Prepare` or `Record`, and the device opens no frame. Then the loop blocks in `WaitForEvents(1 s)` (as HelloWindow does, `samples/HelloWindow/HelloWindowApp.cs:161-170` at `2cf5dfc`), unless an exit was requested, and rebases the frame clock. Simulation pauses with rendering, and `Rebase` drops the paused time instead of clamping it into a spiral (the spiral counter doesn't move). Running simulation while minimised (dedicated servers, networking in M7) is a later option behind `FrameLoopOptions`.
- **Frame limit.** `FrameLimit` counts frames that ran (rendered, or simulated under `NoSurface`), splash frames included, as HelloWindow's `--frames` does. Minimised iterations don't count, and don't advance `FrameNumber`.
- **Zero allocation.** A steady-state frame allocates no managed memory: the loop has no LINQ, closures or string building; module and frame-hook lists are arrays; `FrameContext` and `RenderTarget` are passed by `in`; `FixedStepClock`, the platform pump, the render-interface frame calls and `Schedule.Run` are all allocation-free by their notes. The host measures every iteration with `GC.GetAllocatedBytesForCurrentThread()` and adds it to `SteadyStateAllocatedBytes` unless the frame is **non-steady**. The host marks a frame non-steady itself when it is the first frame of a phase, when it recreated a swapchain or recovered the device, when it pumped a display event (`DisplayAdded`, `DisplayRemoved`, `DisplayContentScaleChanged` or `DisplayCurrentModeChanged`, which rebuild `IPlatform.Displays` and allocate, `docs/design/platform.md:46`), and when a schedule's `SystemCount`, read just before that schedule's `Run`, differs from its value before its previous `Run` (an added system makes the next `Run` rebuild, which allocates; a system added to `FixedUpdate` during `Update` therefore marks the next frame, the one that rebuilds). Game and module code calls `EngineContext.MarkFrameNonSteady()` for a frame in which it did load-time work: creating GPU objects, adding sync points, loading. The total and the steady frame count go into `HostRunResult` and the exit log line (`managed bytes allocated over N steady-state frames`, the line HelloWindow's CI already reads).

## 5. The splash

The BRUTAL logo is shown before gameplay, unaltered except for scaling, for long enough to be legible (BRUTAL `LICENSE.txt:23-28`; docs/03, [Architecture 3.23](../03-architecture.md#323-brutal-licence-compliance-features)). The M0 sample proved the rules; Runtime promotes its types instead of reinventing them.

```csharp
public sealed record SplashOptions
{
    public bool Enabled { get; init; } = true;                                    // false: see "Turning it off"
    public TimeSpan BrutalLogoDuration { get; init; } = TimeSpan.FromSeconds(2);  // at least 2 s
    public IReadOnlyList<SplashLogo> GameLogos { get; init; } = [];               // shown after BRUTAL's, in order
    public TimeSpan GameLogoDuration { get; init; } = TimeSpan.FromSeconds(2);    // each; 0 < d <= BrutalLogoDuration
}

public sealed class SplashLogo                       // immutable; thread-safe
{
    public static Result<SplashLogo> FromPng(ReadOnlySpan<byte> png);            // InvalidData, Unsupported
    public static SplashLogo FromRgba(int width, int height, ReadOnlySpan<byte> rgba); // straight alpha, sRGB
    public int Width { get; }
    public int Height { get; }
}
```

**What is promoted from HelloWindow** (all become `internal` in Runtime, with their tests moved from `tests/HelloWindow.Tests`):

| M0 type | In Runtime |
|---------|-----------|
| `SplashLayout.Fit` (`samples/HelloWindow/Splash/SplashLayout.cs:19` at `2cf5dfc`) | Unchanged: centred, scaled down to fit inside a 32-pixel margin (`samples/HelloWindow/HelloWindowApp.cs:16` at `2cf5dfc`), never up, aspect kept |
| `SplashTimeline` (`samples/HelloWindow/Splash/SplashTimeline.cs:70` at `2cf5dfc`) | **Promoted and changed**, so its tests move and change too. Kept: the 2.0 s floor (`MinimumSeconds`, `:20`), counting frames when headless (`HeadlessFrames = 120` at the default, `:27`), never ending early, never coming back once complete. Changed: (1) one timeline per logo, with its duration from `SplashOptions` (frames when headless: `ceil(seconds * 60)`); (2) windowed timelines are fed the on-screen credit below instead of raw timestamps, so `ShowsSplash(frame, timestamp)` becomes `Presented(long presentTimestamp, bool previousFramePresentedThisLogo)` plus `IsComplete`; (3) `Skip()`, which ends the logo only once its 2.0 s floor has passed (the BRUTAL logo) or at any time (game logos) |
| `LogoCompositor.Composite` (`samples/HelloWindow/Splash/LogoCompositor.cs:22` at `2cf5dfc`) | Unchanged: composite onto black once at load, so drawing needs no blending |
| `SplashStatistics.Presented` (`samples/HelloWindow/Splash/SplashStatistics.cs:26` at `2cf5dfc`) | Unchanged: the exit log line `splash: X frames over Y s, scene: Z frames` |
| `SplashCapabilities.Choose` (`samples/HelloWindow/Splash/SplashCapabilities.cs:26` at `2cf5dfc`) | **Not promoted.** It picks between `vkCmdBlitImage` and `vkCmdCopyImage` on Vulkan format features (`using Brutal.VulkanApi;`, `samples/HelloWindow/Splash/SplashCapabilities.cs:1-2` at `2cf5dfc`). The render interface has no blit, and drawing a quad works on every swapchain (below), so there is no capability to choose. Its role, failing set-up loudly instead of skipping, stays: any splash set-up failure is a fatal `Splash` step |
| `SplashLogo.Load` (SDL_LoadPNG, `samples/HelloWindow/Splash/SplashLogo.cs:38` at `2cf5dfc`) | Replaced by a managed PNG decoder (below): Runtime may not call native code |

**Decoding.** Native interop is for backend projects only ([Coding standards](../07-coding-standards.md#native-interop-rules-engine-side)), so Runtime can't call `SDL_LoadPNG`. It decodes PNGs itself with an **internal** `PngDecoder` over the BCL's `ZLibStream`; no new dependency. The decoder is internal: its only public entry is `SplashLogo.FromPng`, which games need because in M1 Runtime is the only engine code that can turn a PNG into pixels without native calls (cooked textures replace it in M2). The alternative, an image-decoding member on `IPlatform`, would change the platform note. `FromPng` takes untrusted bytes, so the decoder is bounded:

| Rule | Failure |
|------|---------|
| Input at most 64 MiB; the 8-byte signature first | `Unsupported` / `InvalidData` |
| Chunks: each length at most 2³¹ - 1 and inside the input; every CRC-32 checked, ancillary chunks included; each type four ASCII letters (`A`-`Z`, `a`-`z`); `IHDR` first (length 13, once), `IDAT` chunks contiguous with at least one, `IEND` last with length 0 and nothing after it | `InvalidData` |
| `IHDR`: bit depth 8, colour type 2 (RGB) or 6 (RGBA), interlace 0 | others `Unsupported`; compression or filter method not 0, a zero size: `InvalidData` |
| Width and height at most 8,192 each, and `width × height` at most 16,777,216 pixels (64 MiB of RGBA), computed with checked arithmetic **before** any pixel buffer is allocated | `Unsupported` |
| The concatenated `IDAT` data is inflated into a buffer of exactly `height × (1 + width × bytesPerPixel)` bytes; the stream is then read to its end, which makes zlib verify the Adler-32 checksum, and any further output byte is an error. `IDAT` data left after the zlib stream's end is also an error, detected as the input stream's `Position` still short of its `Length`: on .NET 11, `ZLibStream` stops at the end of the zlib stream, while on net10.0 it consumes trailing bytes silently (scratch probe, review of this note). So this one check needs the retarget to .NET 11 (#68), which lands before R3c. A decompression bomb can therefore never produce more than that buffer | short, long or corrupt output: `InvalidData` (`ZLibStream`'s `InvalidDataException` is caught and mapped) |
| The `IDAT` data ends before its zlib stream's Adler-32 checksum does (all four trailer bytes missing, or only some). `ZLibStream` on .NET 11 treats a stream missing its trailer bytes as a normal end, so the decoder appends one guard byte to its copy of the `IDAT` data and requires the input stream's `Position` to equal the `IDAT` length exactly: a `Position` past it means zlib consumed the guard byte, so the data ended before the stream did | `InvalidData` |
| Filter types 0-4 per row; any other filter byte | `InvalidData` |
| Unknown critical chunks (upper-case first letter) other than `PLTE`, which is ignored for these colour types | `Unsupported` |
| `tRNS` on colour type 2: 6 bytes long, before the first `IDAT` and at most once (otherwise `InvalidData`); at bit depth 8 only the low byte of each 16-bit sample is used, as the PNG specification has decoders mask the unused bits; pixels equal to its RGB value get alpha 0, the others 255 (`tRNS` on type 6 is invalid PNG: `InvalidData`). `gAMA`, `cHRM`, `iCCP`, `sRGB`, `sBIT` and other ancillary chunks are skipped: pixels are taken as sRGB-encoded, which is what `LogoCompositor` assumes | as stated |

The BRUTAL logo is 712x168, 8-bit RGBA, non-interlaced and `IDAT`-only, so it is well inside these rules.

**Drawing through the render interface.** At the `Splash` step the host composites each logo onto black (`LogoCompositor`, RGBA order), uploads it once with `WriteTexture` into a `Sampled | CopyDestination` texture, and creates one pipeline per colour-target format: a quad from the vertex index, a linear sampler, opaque output, and push constants holding the destination rectangle. The internal splash renderer records into any colour-target view with its size and format; the loop gives it the acquired swapchain image, and the GPU test gives it an offscreen texture (section 11). Its SPIR-V is cooked from a `splash.slang` source by `tools/BrutalEngine.Cook` and embedded in Runtime ([ADR-0012](../adr/0012-m1-shader-cooking.md)). Each splash frame begins a render pass on the acquired image with `LoadOp.Clear` to opaque black and draws the logo into `SplashLayout.Fit`'s rectangle. The logo texture is `Rgba8UnormSrgb` on an sRGB swapchain and `Rgba8Unorm` on a UNORM one, so a 1:1 draw at the fitted (integer) rectangle samples texel centres and should reproduce the composited bytes exactly, as M0's blit did on the reference machine (`samples/HelloWindow/README.md:79` at `2cf5dfc`); the splash GPU test checks it. **Precision policy:** UNORM targets must match byte for byte. The Vulkan specification allows a small error in sRGB conversion, so on sRGB targets the test accepts a difference of at most 1 per channel, with that reason in a comment next to the tolerance; anything more fails. No other tolerance is allowed. The pipeline is recreated when `Recreated` reports a new swapchain format. The splash registers as an `IGpuResourceOwner` (`docs/design/graphics.md:750`), so device loss during the splash recreates the texture and pipeline and the timeline carries on.

**Timing and skipping.**

- The BRUTAL logo comes first and lasts `BrutalLogoDuration` (at least 2.0 s, `ArgumentOutOfRangeException` below that). Nothing skips it before 2.0 s of on-screen time (credited as below). When its time is up it ends by itself; with a longer `BrutalLogoDuration`, a key press, mouse button or (later) gamepad button ends the rest of it, which is docs/01's "skippable-after-legible splash" (`docs/01-vision-and-scope.md:77`).
- The press that ends the splash also reaches the game's first frame: the splash doesn't consume it, and it stays in the event batch that frame's `IPlatform.Events` holds.
- Windowed runs time each logo on a **splash clock that counts only time the logo was on screen**. It doesn't use `FrameTiming.Delta`, which measures from the previous frame's start and so would include set-up before the first splash frame, a slow first frame, or a recovery:
  - After every **presented** frame (acquire `Acquired` or `Recreated`, and `SubmitFrame` `Ready`: section 4), the host reads `IPlatform.Clock.GetTimestamp()`: that frame's present timestamp `t_k`.
  - Frame `k` credits `t_k - t_(k-1)` to a logo only when frames `k-1` and `k` both presented that same logo. A logo's first presented frame credits 0, and so does the first presented frame after a frame that didn't present it (a `Skipped` or `Minimised` acquire, a lost device, a minimised wait). Gaps are never credited, even when the old image may still have been visible.
  - At the start of each frame the timeline decides from the credit so far, so the logo is complete only once at least its duration lies between two of its own presents. The next content is queued by a later present, so the logo stays queued for at least that long, plus one more frame.
  - **The baseline** is the logo's first present, not the frame clock's: set-up (decode, upload, pipelines), the time before the first loop frame and a slow first frame are never counted. The host also rebases the frame clock just before the first loop frame, so the first `FrameTiming.Delta` doesn't hold the set-up time either.
  - **Compared with M0**, which measured from the timestamp at which the first splash frame was decided (`samples/HelloWindow/Splash/SplashTimeline.cs:80-88` at `2cf5dfc`): M0 counted the first frame's own recording and submit, and any minimised time, as logo time. This rule counts neither, so it is never shorter than M0's on screen.
  - What "on screen" can't capture: the render interface has no present-timing feature, so the time from queueing a present to its display isn't observable. With FIFO presentation that latency is bounded by the swapchain's image count and affects the logo's first present and the next content's first present alike. The extra frame above is the margin.
  - A simulation of the rule (60 Hz, present queued 4 ms after the frame starts, logo duration 2.0 s), which `SplashTimelineSimulationTests` runs against the real timeline. The 60 Hz period isn't a whole number of nanoseconds, so a host's integer clock sees it rounded down (16,666,666 ns) or up (16,666,667 ns), and the figures depend on which. Rounded down, 120 periods fall 80 ns short of 2.0 s, so the logo needs one more frame; rounded up, they reach 2.0 s. On screen, rounded down and rounded up: with no set-up, 0.2 s or 0.6 s of set-up, 2.033 s and 2.017 s; with a 0.5 s first frame, 2.021 s either way; with a 0.3 s `Skipped` gap, 2.367 s and 2.350 s; with a 0.8 s recovery, 2.867 s and 2.850 s (the gap isn't credited); minimised for 3 s, 2.067 s and 2.050 s visible; and with a 1.5 s stalled frame that still presents, 2.033 s and 2.017 s (the stall lies between two presents of the logo, so it is credited, while the frame clock, at a 1 s `MaxFrameDelta`, clamps that frame's delta). Each is at least 2.0 s.
- `Offscreen` runs count presented frames of each logo instead (the first 120 at the default, `samples/HelloWindow/HelloWindowApp.cs:131` at `2cf5dfc`), so CI exercises the splash and the game deterministically.
- **Game logos** follow, each for `GameLogoDuration` and skippable at any time. The debug overlay never draws during the splash (section 9), so nothing covers a logo. They are drawn by the same code and fitted the same way, then scaled down further if needed so that each covers no more pixels than the BRUTAL logo did in the same window, and no game logo lasts longer than BRUTAL's: the BRUTAL logo is then never less prominent than another party's (LICENSE 2.2).
- **`NoSurface` runs** have no splash: the product "is not capable of displaying graphics" there, the exception LICENSE 2.2 itself names.

**Turning it off.** The splash is on by default and configurable (docs/03 3.23). `Enabled = false` skips it, logs a `Warning` naming BRUTAL LICENSE 2.2, and is the game developer's decision and responsibility, as docs/01 says. There is no command-line option for it, so a player can't remove it.

**Shipping the logo.** `src/BrutalEngine.Runtime/Splash/LOGO_BRUTAL_WHT.png`, byte-for-byte BRUTAL's `docs/branding/LOGO_BRUTAL_WHT.png` (SHA-256 `6e259ecd95b6e0cbc52744b59ffeee3646be9ba4d8b640d9864938c49fdb9556`), is embedded in `BrutalEngine.Runtime.dll` as a manifest resource, so it can't be missing from a build, and a test pins the hash. HelloWindow keeps its copy until the rewrite (S1) deletes it.

### Licence duties

| Duty | Met by |
|------|--------|
| BRUTAL LICENSE 2.2: the logo, before gameplay, unaltered but for scaling, legible, no less prominent than other logos (BRUTAL `LICENSE.txt:23-28`) | [The splash](#5-the-splash): drawn before `IGame.Initialize`, embedded byte for byte, scaled only, at least 2.0 s on screen between its own presents (gaps and set-up never counted), game logos capped. Turning it off is logged |
| BRUTAL LICENSE 2.3: `NOTICE.txt` alongside the product (`LICENSE.txt:30-31`) | Every engine package already carries `NOTICE.txt` (`src/Directory.Build.props:51-52`). Copying it next to a game's executable is the publish step's job, M2 (`docs/06-ci-cd-and-release.md:129`); in M1 the samples do it with their own target (`samples/HelloWindow/HelloWindow.csproj:40-126` at `2cf5dfc`) |
| BRUTAL LICENSE 1.0: the copyright and permission notice in all copies (`LICENSE.txt:12-13`) | BRUTAL's packages carry `LICENSE.txt`; copied into game output by the M2 publish step, by the samples' target in M1 |
| BRUTAL LICENSE 2.1: the copyright notice in the credits (`LICENSE.txt:20-21`) | The credits API ([Architecture 3.23](../03-architecture.md#323-brutal-licence-compliance-features)), not in M1: it lands in Runtime with M5's UI, which can show a credits screen. `CREDITS.txt` generation moves from HelloWindow into the M2 publish step |
| BRUTAL LICENSE 4.0: third-party licences in `LICENSES/` (`LICENSE.txt:41-43`) | The M2 publish step ([Architecture 3.23](../03-architecture.md#323-brutal-licence-compliance-features)); the samples' target in M1 |
| docs/03 3.23: splash module, credits API, publish copies and a test | Splash: [this section](#5-the-splash) and [testing](#11-testing). Credits: M5. Publish copies and their test: M2 |

No engine package is published to NuGet in M1, so every M1 product is a sample built in this repository, and the samples' targets meet 1.0, 2.1, 2.3 and 4.0 until the M2 publish step replaces them.

## 6. Crash reports

docs/03 ([Architecture 3.5](../03-architecture.md#35-error-handling)): an unhandled exception is caught at the host boundary, a crash report is written to the user data directory, an OS message box is shown, and the process exits non-zero.

```csharp
public sealed record CrashReportOptions
{
    public bool Enabled { get; init; } = true;
    public int MaxReports { get; init; } = 10;           // newest kept; 1..1000
    public bool ShowMessageBox { get; init; } = true;    // never when headless or under CI
}
```

- **Caught where.** `Execute` wraps everything after `Configure` in one `try`/`catch` on the main thread, so exceptions from game code, systems, modules and the engine all arrive there. `OutOfMemoryException` is caught too, on a best-effort basis. A stack overflow can't be caught by .NET and isn't reported. Exceptions on other threads reach an `AppDomain.UnhandledException` handler that the host registers at `Logging` and removes at exit. It writes the report from that thread with no message box, and then the runtime ends the process with its own exit code, not 70. (M1 starts no engine threads; BRUTAL's and the BCL's might.)
- **What is safe after a crash.** Nothing that might touch the GPU or game state: no `IGame.Shutdown`, no module `Stop`, no world access, no GPU call through `GraphicsDevice` (device disposal waits for idle without a bound, section 4), and no platform or device disposal (the surface must go before the window, and the device might hang). The host writes the report from data it already holds, shows the message box, flushes and disposes the log sinks, and returns `Crashed` (70); process exit reclaims the rest. A crash during shutdown follows the same rule.
- **Audio and assets after a crash** (from M2) are abandoned like the world: no `Dispose` and no `Update`. Both would run game code: the database's loaders release game assets, and `Update` disposes the effects and stream sources the audio thread retired ([audio note section 4](audio.md#4-threads-and-queues)). So that the device doesn't keep playing voices already queued, looped ones included, until the process exits, the main-thread crash path (the `catch` in `Execute`) calls `IAudioEngine.HaltOutput()` ([audio note, the engine](audio.md#the-engine)) on the engine step 80 left, while that engine is alive: output goes silent from the next block on, and nothing is collected or disposed, so no game code runs. An exception from it is logged at `Error` and the crash report continues. `HaltOutput` keeps the owner-thread rule, so two paths don't call it: the `AppDomain.UnhandledException` handler, which runs on the faulting thread and relies on the existing path instead (the runtime ends the process at once, which closes the device), and a crash after step 80's undo has disposed the engine, whose device is already closed.
- **Contents** (UTF-8 text, so a player can read and paste it):

```text
BrutalEngine crash report
Application: <Organization>/<Application> <ApplicationVersion>
Engine: BrutalEngine.Runtime <informational version>
Time: <UTC, ISO 8601>   Run: <run id>
Step: <HostStep>   Phase: <HostPhase>   Frame: <FrameNumber>

== Exception ==        Exception.ToString(): type, message, stack, inner exceptions (or "== Error ==": a HostFailure)
== System ==           OS description and architecture, .NET version, processor count, video driver, headless mode,
                       window pixel size, graphics adapter (name, driver, API version), all cached at start-up
== Frame timings ==    the last 120 frame deltas in ms, FixedUpdateRate, SpiralCount, StepCount
== Log tail ==         MemoryLogSink.CopyTo, oldest first, one "timestamp LEVEL [Category] message" line each
== Log file ==         its path, or the file sink's Fault
```

- The log tail is read with `MemoryLogSink.CopyTo(Span<MemoryLogRecord>, Memory<byte>)` (`src/BrutalEngine.Core/Logging/Sinks/MemoryLogSink.cs:164`) into buffers of `CapacityEntries` records and `CapacityBytes` bytes, which always receive everything ([logging note](logging.md#memorylogsink)). Allocating on this path is fine. The frame timings come from a ring of 120 `long`s the loop fills, allocated at start-up. The report doesn't try to say whether the process runs JIT or NativeAOT: no reliable runtime check exists.
- **Location.** `<user data>/crashes/crash-<yyyyMMdd-HHmmss>-<run id>.txt`, written with `System.IO`, not the VFS, for the same reason as the log file: it must work while things are failing (`docs/design/platform.md:447`). When that name is taken (a second report of the run in the same second, such as a teardown crash after a failed recovery's report, or another thread's report racing the main thread's), the report takes the first free name of `-2` to `-9` added before `.txt`. Each file is created only if it doesn't already exist (`FileMode.CreateNew`), so no report replaces another, even one a racing writer created; with all nine names taken, the write fails. Without a user data directory, the fallback directory of section 7. After writing, only the newest `MaxReports` files matching `crash-*.txt` are kept, ordered by name without `.txt`, so a suffixed report counts as newer than the name it follows.
- **Message box**, only after the report is written or has failed (platform note section 8), chosen by section 2's rule: the title "<Application> stopped unexpectedly", and the report's path, or "No crash report could be written; see the log." when there is none.
- **Each stage is guarded on its own**, so the crash path never throws out of `Execute`:
  - *Building the text:* each section is built in its own `try`. If `Exception.ToString()` throws (game exception types can override it), the section holds the exception's type name, its `Message` if that can be read, and a line saying `ToString` threw, with that exception's type. Any other failing section is replaced by one line naming the failure.
  - *Writing:* creating the directory, writing the file and trimming old reports are one guarded stage. If the write fails, `CrashReportPath` is null; if only the trim fails, the report exists and `CrashReportPath` keeps its path. Either way the reason goes to standard error (itself guarded) and the log.
  - *The message box:* a failed or throwing call is ignored after a line on standard error.
  - *Flushing and disposing the log sinks:* guarded the same way.
- **Exit code** `Crashed` (70), whatever happened in those stages. `HostRunResult` carries the exception, and `CrashReportPath` is null when reports are disabled or the write failed.

## 7. Logging

The host builds one `Logger` at the `Logging` step and passes it everywhere (no global instance, [logging note](logging.md#rules)):

```csharp
public sealed record LoggingOptions
{
    public LogLevel MinimumLevel { get; init; } = LogLevel.Information;
    public bool Console { get; init; } = true;
    public bool File { get; init; } = true;                  // <user data>/logs/engine.log
    public int MemoryTailEntries { get; init; } = 1000;      // the crash report's and the overlay's tail
    public int MemoryTailBytes { get; init; } = 256 * 1024;
    public IReadOnlyList<ILogSink> AdditionalSinks { get; init; } = []; // the game's; not owned by the host
}
```

- **Sinks** (internal `HostLogging`), in the logger's order: `ConsoleLogSink` (standard output and error) unless `Console` is off, `MemoryLogSink(MemoryTailEntries, MemoryTailBytes)`, exposed as `EngineContext.LogTail` and always present, the rotating file sink unless `File` is off, then `AdditionalSinks`. The minimum level is the command line's `--log-level`, else `MinimumLevel`. Validation (section 1): `MinimumLevel` a defined `LogLevel`, `MemoryTailEntries` at least 1 and `MemoryTailBytes` at least 64 (the memory sink's floors), and no null `AdditionalSinks` entry. Categories: `Runtime` for the host, `Game` for the game, a module's name for each module, and `Platform`, `Graphics` and `Brutal.*` from the services ([platform note section 10](platform.md#10-native-status-checks-and-the-brutal-log-bridge)).
- **The file sink needs a directory that only exists later.** A logger's sinks are fixed when it is created (`LoggerOptions.Sinks`, `src/BrutalEngine.Core/Logging/LoggerOptions.cs:24`), but the user data directory comes from the platform, which is created with the logger. So the third sink is an internal `DeferredFileLogSink`: until the `UserData` step it drops entries (the memory sink has them); at that step the host creates a `RotatingFileLogSink` with `Directory = Path.Join(userDataDirectory, "logs")` (absolute, as the decision requires), replays the memory tail into it as `LogEntry` values (a public `ref struct` with init properties, `src/BrutalEngine.Core/Logging/LogEntry.cs:16`), and forwards from then on. Attaching happens on the main thread before the host starts anything that logs from another thread, so no entry is doubled. Boot entries are lost only if more were logged before `UserData` than the memory tail holds (`MemoryTailEntries`, `MemoryTailBytes`); the host then writes the tail's `DroppedCount` at that moment as the file's first line ("N earlier boot entries didn't fit in the memory tail"), so a gap is never silent.
- **Fallback directory.** If `UserData` degrades (`GetUserDataDirectory` fails, or the directory can't be created), the log file goes to `Path.Join(Path.GetTempPath(), Organization, Application, "logs")`, with the degradation's warning among its replayed boot lines. Crash reports use the same fallback, in its `crashes` folder (section 6). A file sink that faults drops lines by design; the host reports its `Fault` (`src/BrutalEngine.Core/Logging/Sinks/RotatingFileLogSink.cs:175`) as a `Warning` when the file is attached already faulted (a directory that can't be created or a file that can't be opened), and as its own `Error` line at exit, before the logger is flushed and disposed, whenever it faulted (a fault later in the run is reported only there). The run's exit code doesn't change. The crash report's use of it is #380's.
- **The BRUTAL log bridge** (P6) needs nothing from the host beyond `PlatformOptions.Logger`: Platform.Sdl3 installs it at creation and disables it at `Dispose` (`docs/design/platform.md:534`). The host disposes the platform before the logger.
- **Order at exit:** the logger is flushed and disposed last, after the platform, and the host then disposes the sinks it created, the console and file sinks (never `AdditionalSinks`, which the logger only flushes; the memory tail stays readable). After a GPU timeout the platform is abandoned, not disposed (section 4); the logger and the host's sinks still go last, in the same order.

## 8. The headless host

TestUtilities' "headless host stub" (`docs/04-repo-layout.md:64`) lands with R1a and R1e in `tests/TestUtilities` (namespace `BrutalEngine.TestUtilities`; whichever issue needs the project first creates it). It runs the real `GameHost.Execute` with test backends.

```csharp
namespace BrutalEngine.TestUtilities;

public sealed class HeadlessHost : IDisposable
{
    public HeadlessHost(HeadlessHostOptions options);
    public FakePlatform Platform { get; }
    public ManualTimeProvider Time { get; }
    public HostRunResult Run<TGame>(int frames) where TGame : IGame, new();
    public HostRunResult Run(IGame game, int frames);
    public void Dispose();                               // ends the platform and deletes its temporary folders
}

public sealed record HeadlessHostOptions
{
    public EngineOptions Engine { get; init; } = new() { Organization = "Tests", Application = "Headless" };
    public IGraphicsBackend? Graphics { get; init; }       // null: NoSurface; set: G2b's fake backend
    public TimeSpan FrameTime { get; init; } = TimeSpan.FromSeconds(1.0 / 60);   // clock advance per pump (with graphics)
    public Func<Logger, Result<IAudioBackend>>? AudioBackend { get; init; }      // null: a silent engine (section 15)
}

public sealed class FakePlatform : IPlatform            // scripted events, fake windows, recorded message boxes
{
    public void Enqueue(in PlatformEvent platformEvent);
    public IReadOnlyList<MessageBoxRequest> MessageBoxes { get; }
    // plus the IPlatform members
}

public sealed class ManualTimeProvider : TimeProvider
{
    public void Advance(TimeSpan delta);
    // GetTimestamp and TimestampFrequency return the scripted time
}
```

- **What it fakes:** the operating system and, optionally, the GPU. `FakePlatform` has no SDL: its windows have the sizes and states the test sets, a fake `IVulkanSurfaceSource` that only a fake backend accepts, events the test enqueues, a base directory and a user data directory in fresh temporary folders, and message boxes recorded instead of shown. Graphics is the in-memory fake backend from the render interface's split (G2b). The real Vulkan backend can't use a fake surface, so real-GPU coverage comes from the conformance project's offscreen devices (the splash test, section 11) and from samples on the real `SdlPlatform` in `vulkan-smoke`.
- **Which setting wins.** `Run(game, frames)` sets `Engine.FrameLimit` to `frames`, replacing any value in `Engine`. The headless host always replaces `Engine.Backends` with its own (`CreatePlatform` returning its `FakePlatform`, `Graphics` from `HeadlessHostOptions.Graphics`, `ShowFatalError` recording into `FakePlatform.MessageBoxes`, `CreateAudioBackend` from `HeadlessHostOptions.AudioBackend`, no `CreateAudioEngine`). With `Graphics` null it forces `Headless = NoSurface`; with a backend it keeps `Engine.Headless` (`None` or `Offscreen`, which the fake platform only reports). With `AudioBackend` null it forces `Engine.Audio.Silent = true`, so no test opens a real audio device; with one (an `OfflineAudioBackend`, for example) it forces `Silent = false`. The host applies `Engine.CommandLine` over those options, so `Run` throws `ArgumentException` (before anything runs) when the command line has an entry equal to `--frames`, `--headless` or `--no-graphics`, which would override the frame limit and the mode; the engine takes those names only as exact, separate entries. Every other option reaches the run as given. **Time:** `ManualTimeProvider` is the platform's clock. With graphics, each `PumpEvents` advances it by `FrameTime` (standing in for present pacing). Under `NoSurface` the pump doesn't advance it, and `WaitForEvents(timeout)` advances it by the timeout and returns at once, so pacing costs no real time. Tests can also call `Advance` themselves, for example inside a module, to script a long frame.
- **Lifetime and threads.** The platform outlives each run, so a test reads what it recorded after `Run` returns: the run's shutdown disposes only the windows the run left, and `Dispose` ends the platform and its temporary folders. A second `Run` reuses the platform and the clock, and the recorded calls accumulate. The thread that creates the host is its platform's main thread: `Run` and `Dispose` go there.
- **What really runs:** everything in `BrutalEngine.Runtime`: option and command-line handling, the lifecycle and its failure paths, the module registry, the frame loop and `FixedStepClock`, world schedules on a real `EcsWorld`, the splash timeline (and its drawing, with a graphics backend), crash reports into the temporary user data directory, logging, the leak check and the allocation measurement.
- Tests are deterministic and parallel: no SDL, no wall clock, no process-wide state (the one-host-per-process count covers only the default SDL platform).

## 9. The debug overlay

The overlay (ImGui, `BrutalEngine.DebugOverlay`, an L4 host: `tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:40`) is "compiled out of release builds by default" ([Architecture 3.20](../03-architecture.md#320-diagnostics)).

```csharp
public static class RuntimeFeatures
{
    [FeatureSwitchDefinition("BrutalEngine.Runtime.DevelopmentBuild")]
    public static bool IsDevelopmentBuild { get; }    // AppContext switch; default true
}
```

- **Development build** is one AppContext switch. Runtime ships an MSBuild props file (packed under `buildTransitive/`, and imported by the in-repo samples) that sets it to false when the game's `Configuration` is `Release` (`RuntimeHostConfigurationOption` with `Trim="true"`). Overriding the property gives a release build with the overlay or a debug build without it. The switch decides the defaults of `DebugOverlay`, `GraphicsSettings.Validation` and `LeakCheck`.
- **Compiled out.** The host installs the overlay only inside `if (RuntimeFeatures.IsDevelopmentBuild && options.DebugOverlay)`. `[FeatureSwitchDefinition]` lets the trimmer and NativeAOT treat the property as the constant `false` in release builds, so the branch and every overlay type it reaches are removed from the executable. The native ImGui library is still copied by NuGet; leaving it out of release output belongs to the M2 publish step.
- **The hook.** DebugOverlay is below Runtime, so it can't implement `IEngineModule`. Runtime wraps the public `Overlay` in an internal `DebugOverlayModule` (an `EngineModule` named `DebugOverlay`, no dependencies, `Degradable`), added at the `Modules` step before `IGame.ConfigureModules`, so it starts first and its `BeginFrame` and `Prepare` run before every other module's. `EngineOptions.DebugOverlay` (default `true`) turns it off, and it is skipped for `NoSurface`. A run that installs it also asks the device for `GraphicsFeatures.TimestampQueries`, as an optional feature, added to the game's `Graphics.OptionalFeatures` (section 1, "Optional features"). Its registry `Record` is the base no-op: the frame loop calls the overlay's record right after every other module's `Record`, inside the same branch, so it draws on top and never over the splash (LICENSE 2.2: the logo unaltered and no less prominent).
- **The game's input** (from M2): the module's capture becomes `EngineContext.InputCapture` each frame, which the default Input module applies (section 13).
- **As built.** `Start` creates the overlay over `Graphics`, `Platform`, `Window`, `Logger` and `LogTail`; `Stop` disposes it, before the device and the window. It makes no overlay call outside `Running`. Each `BeginFrame` there passes the pumped events and `FrameTiming.Delta`, including the batches a minimised wait pumps in `Running` (a zero delta and no `Layout`, which the overlay allows), after reading the GPU pass times of the newest submitted frame still in its slot that has completed (frames `FrameNumber - 1` down to `FrameNumber - FramesInFlight`, before the device's `BeginFrame` reuses a slot; the last good frame's stay when none has). `Prepare` passes `FixedSteps`, `SpiralCount`, the three loop schedules' `Schedule.GetTimings` (`FixedUpdate`'s `Runs` is the frame's steps) and up to 64 passes, logging once at `Information` when a frame fills them. The record goes into `Acquired` and `Recreated` images only; a failed one is logged once per error kind at `Warning`.
- **Steady frames.** The module marks a frame non-steady when it grows a schedule's timing buffer, when the overlay created GPU objects, when the overlay first draws in a frame slot (the device then creates that slot's upload ring), and when a GPU read has more passes than any before (the device grows its tick buffer; past 64 passes it can't tell). Otherwise its frames allocate nothing. Overlays on several threads of one process (as in a test process running hosts in parallel) contend on the process-wide ImGui lock, and a contended entry allocates on the waiting thread; a game's single host doesn't contend.

## 10. Threading

- **The main thread is the one that calls `Run` or `Execute`.** The host captures Core's `ThreadAffinity` there ([platform note section 9](platform.md#9-threading)); on macOS the platform also requires it to be the process's main thread and fails start-up otherwise. Every `IGame` and `IEngineModule` callback, every frame hook and every schedule runs on it.
- Every `EngineContext` and `ModuleRegistry` member checks the thread and throws `WrongThreadException` naming the API (docs/03, [Architecture 3.2](../03-architecture.md#threading-model)), in every build, as Platform, Graphics and World do. The exception is `RequestExit`, which any thread may call (a volatile flag the loop reads once per frame).
- `FixedStepClock` is not thread-safe (owned by the loop). `EngineOptions` and its records, `SplashLogo` and `HostRunResult` are immutable and thread-safe. The crash handler for other threads (section 6) reads only cached start-up data, the thread-safe `MemoryLogSink`, the frame-timing ring (a torn read there costs one wrong number in a report), and the run's step, phase and frame count, which the main thread writes without synchronisation: single-word reads, each read once, so at worst the report's `Step`, `Phase` or `Frame` line is stale, never torn.
- **No static mutable state** beyond `GameHost`'s `static int` run count (section 1): the host's state lives in a per-run instance, and `RuntimeFeatures` reads its switch through `AppContext`, as the static-state rule requires ([architecture tests](architecture-tests.md#rules)).

## 11. Testing

| Area | Tests (`tests/BrutalEngine.Runtime.Tests` unless noted) |
|------|------|
| Fixed-step clock (R2) | Unit tests for each rule of section 4, including `Advance` at the baseline's own timestamp (0 steps), a clamped frame, the carried remainder, and `Rebase` clearing the accumulator without moving any counter. CsCheck property tests over random timestamp sequences (with `Rebase` calls mixed in), rates, frequencies and limits: after every call, the steps since the last `Rebase` equal `floor(sum(used_i) * rate / frequency)` and the accumulator equals the remainder; `Alpha` is in `[0, 1)`; `SpiralCount` equals the number of frames whose elapsed time exceeded `maxTicks`; splitting an unclamped delta across frames gives the same steps; the same input always gives the same output. Allocation test: 1,000 `Advance` calls allocate 0 bytes |
| Registry (R1c) | Dependency order, ties in registration order, cycles and unknown names (`InvalidOperationException` before any start), `Add` outside `ConfigureModules`, invalid and duplicate names, a fatal start failure stopping the started modules in reverse, a degradable failure cascading to dependants, `Stop` exceptions logged while the others still stop, thread checks |
| Lifecycle (R1d, R1e) | `GameHost.Execute` with `FakePlatform`: the step order recorded by probe modules, including `World` before `Modules` and the world disposed after `ModulesStop` and before the leak check; a failure injected at every fatal step gives exit 3 or 4 and undoes exactly the completed steps in reverse; degradable failures continue and are listed in `HostRunResult.Degradations`; the three schedules are built right after `IGame.Initialize`; the message-box rule (a live custom platform gets `ShowMessageBox`, a platform that never started gets `ShowFatalError`, none when headless or under `CI`); misuse throws before anything starts |
| Frames (R1e, R1f) | With G2b's fake backend: `FixedUpdate` runs exactly the clock's steps; phases switch once; the acquire comes after `Prepare`; frame-module order with the overlay last and only in `Running`; each `AcquireStatus`; minimised windows wait and rebase without raising `SpiralCount`; `FrameLimit`. Device loss through the fake backend's fault seam: a reported loss calls `Recover` and the owners, a failed recovery writes a report and exits 4, a `TimedOut` loss calls neither `Recover` nor `GraphicsDevice.Dispose` and exits 4. Allocation: 1,000 steady-state frames with a world schedule and a frame module allocate 0 bytes, also under Windows dynamic coverage; a frame with a display event, an added system or `MarkFrameNonSteady` isn't counted |
| Options (R1b, R1g) | Option validation, including `Path.IsPathFullyQualified` (`\x` and `C:x` rejected on Windows). Command line: every option, every error (exit 64) with a table of bad inputs. `engine.json`: every key, invalid JSON, unknown keys and bad values ignored with warnings, precedence code < file < command line, a file adapter that matches nothing falling back to `Auto`, file-requested validation retried without it, the same two values from the command line staying fatal |
| Logging (R1h) | Deferred file sink: boot lines before `UserData` reach the file once, in order; an overfull boot tail writes the dropped-count line; the fallback directory; the `Fault` report |
| Splash logic (R3a, R3b, R3f) | The promoted unit tests (layout, compositor, statistics), and the changed timeline's, each asserting that the BRUTAL logo spends at least 2.0 s between its first present and the next content's first present, not counting gaps: a long set-up before the first frame (no credit before the first present), a long first frame, a long gap after a `Skipped` or lost frame (the frame after it credits 0), a minimised period, and a frame clock whose `Delta` is clamped at a `MaxFrameDelta` of 1 s; headless frame counts, the 2.0 s floor that no input can shorten, game-logo skipping, area and duration caps, the `Enabled = false` warning, no overlay during the splash |
| PNG decoder (R3c, R3d) | The BRUTAL logo decodes to the RGBA bytes `SDL_LoadPNG` gives (a hash recorded from the M0 path); every filter type; `tRNS` on RGB; skipped ancillary chunks. Each rule of section 5's table fails as stated: bad signature, bad CRC, chunks out of order, non-contiguous `IDAT`, data after `IEND`, unsupported depth, colour type and interlace, a width, height or pixel budget one over the limit (and a 2³¹ x 2³¹ header) rejected before allocating, truncated input at every chunk boundary, inflate output one byte short and one byte long, a corrupted Adler-32, and a bomb (a few KiB that inflate to gigabytes) failing at the expected length. CsCheck: random images round-trip through a test-side encoder over `ZLibStream`; random byte strings never throw and never allocate more than the budget. The embedded logo's SHA-256 |
| Splash on the GPU (R3e; `SplashRendererGpuTests` under the `Gpu` trait here rather than in the conformance project, because the renderer is internal to Runtime; lavapipe in CI's `vulkan-smoke` job, the RTX 2070 SUPER locally) | An offscreen device (no `CompatibleWindow`). For each of `Bgra8UnormSrgb`, `Bgra8Unorm`, `Rgba8UnormSrgb` and `Rgba8Unorm`, with the BRUTAL logo and with a logo of distinct, partly transparent colours: a `ColorTarget \| CopySource` texture of the logo's size plus the margins, the splash pass recorded into it, `CopyTextureToBuffer` into a `Readback` buffer (`BytesPerRow` a multiple of 256, graphics note section 6), `WaitIdle`, `TryReadBuffer`, then a comparison with the logo composited onto black in that byte order: exact on UNORM, at most 1 per channel on sRGB (section 5's policy). A smaller target checks that a scaled logo stays inside the fitted rectangle with black around it: a logo of alternating columns scaled exactly 2:1 gives their average in every pixel of the rectangle, which also pins the linear sampler. Validation clean, leak-free |
| Crash reports (R4a, R4b) | Without killing the test host: games that throw in `Initialize`, in a system and in `Shutdown` each return 70 with the report in the temporary user data directory, every section present, the log tail ending with the last line logged, and no graphics call after the throw (the fake backend counts calls). Each guarded stage failing on its own still returns 70: an exception whose `ToString()` throws (the report names it), a write that fails (the user data path is a file: `CrashReportPath` null, the reason on standard error, the box says no report was written), a message box that fails (`FakePlatform` set to fail), reports disabled. Retention keeps `MaxReports`; the other-thread handler is invoked directly, not by crashing |
| Default modules (RM1 to RM6, section 19) | Through `HeadlessHost` and `GameHost.Execute`'s test seams: each row of section 13's table (names, order, failure policies, `DependsOn`), each option of section 14 with a non-default value reaching what it configures (one row per option and per `Configure` hook, so a dropped value fails) and each validation error; each removed default giving section 14's dependants table; steps 80 and 90 in order, their failures (degraded audio with its message and `Degradations` entry, fatal database and pack failures with exit 3), their teardown and partial-teardown order recorded by probes, with `res://` restored to the `DirectoryFileSystem` before the pack is disposed (a read through `res://` between the two succeeds), a borrowed database left undisposed; `BeginFixedStep` called exactly `Steps` times before the `FixedUpdate` runs and never outside `Running`; the Audio module's `EndFrame` after a game module's; `ProcessCompletions` and `Update` on minimised iterations; the overlay's capture reaching `EngineContext.InputCapture` and `None` without an overlay; `InputMapLoader` registered only when free. Allocation: 1,000 steady frames with the three defaults (a silent engine, an idle database, a service with a map) allocate 0 bytes. The pre-options fatal report and the usage text with `--project` (section 16) by table |
| Architecture | Runtime and TestUtilities are referenced by `tests/BrutalEngine.Architecture.Tests` (layering, binding surface, static state) |
| NativeAOT | The rewritten HelloWindow (S1) and SpriteStress publish on Runtime and run in `vulkan-smoke` on the real `SdlPlatform`; the overlay switch is checked by publishing with it off and asserting no `BrutalEngine.DebugOverlay` type is in the output's symbol map (R5) |

Mutation self-checks, for example: accumulate the unclamped delta; keep the accumulator across `Rebase`; leave a started module unstopped after a later failure; let a key press skip the BRUTAL logo before 2 s; call `GraphicsDevice.WaitIdle` on the crash path; drop the inflate length bound.

## 12. Issue split

M1's split, kept as the record of how the Runtime was built (every row has merged; Not verified lists the numbers). M2's Runtime issues are section 19.

Estimates are line by line: source including XML docs, `PublicAPI.Unshipped.txt` entries, and tests (plus project files where an issue creates a project). Recent issues ran 2 to 2.5 times over estimates that counted source alone, so each part below is sized at about 500 and none over 800.

| Issue | Scope | Blocked by | Src + docs | API | Tests | Est. |
|-------|-------|------------|-----------:|----:|------:|-----:|
| R2 feat(runtime): run a fixed-step loop with interpolation | Creates `src/BrutalEngine.Runtime`: `FrameLoopOptions`, `FixedStepClock`, `FrameTiming` (section 4); the Architecture.Tests reference | this note | 230 | 20 | 300 | ~550 |
| R1a test: add the fake platform and manual clock | Creates `tests/TestUtilities` (namespace `BrutalEngine.TestUtilities`): `FakePlatform`, its fake windows and surface source, `ManualTimeProvider` (section 8), with tests of the fakes | P1, P1b | 380 | 0 | 140 | ~540 |
| R1b feat(runtime): add the host options and results | `EngineOptions` (without `Splash`, `CrashReports` and `DebugOverlay`), `GraphicsSettings`, `HostBackends`, `HostExitCode`, `HostRunResult`, `HostFailure`, `HostStep`, `HostPhase`, `RuntimeFeatures` and its props file, all validation | R2; P1; G1, G2b; W1 | 400 | 95 | 150 | ~650 |
| R1c feat(runtime): add the module registry and engine context | `IEngineModule`, `ModuleInfo`, `ModuleFailurePolicy`, `ModuleRegistry`, `ModuleStatus`, `ModuleState`, `EngineContext` (section 3) | R1b, R1a | 300 | 50 | 220 | ~570 |
| R1d feat(runtime): run the host lifecycle without graphics | `IGame`, `Game`, `GameHost`; the steps of section 2 except the graphics ones; the world; partial teardown; the message-box rule; the allocator leak check; console and memory logging; the `NoSurface` loop (pump, quit, schedules, pacing, `FrameLimit`) | R1c; P2, P5; W6 | 380 | 20 | 260 | ~660 |
| R1e feat(runtime): render frames and host frame modules | The graphics steps (`VulkanBackend.Create`, window, device, swapchain, the device leak check), the render path of section 4, `IFrameModule`, `EngineModule`, `FrameContext`, `RenderTarget`, swapchain statuses; `HeadlessHost` and `HeadlessHostOptions` | R1d; G2, G5; #79's G3 | 330 | 45 | 230 | ~600 |
| R1f feat(runtime): recover from device loss and measure steady frames | Reported and `TimedOut` loss (section 4), minimised windows, the steady-state measurement and `MarkFrameNonSteady` | R1e; G12 | 160 | 5 | 250 | ~420 |
| R1g feat(runtime): read the command line and engine.json | The option table, usage errors, `engine.json` and its degrading graphics keys (section 1) | R1d | 280 | 10 | 260 | ~550 |
| R1h feat(runtime): log to a file from the start | `LoggingOptions`, `DeferredFileLogSink`, the boot-drop line, the fallback directory (section 7) | R1d | 170 | 15 | 180 | ~370 |
| R3a refactor(runtime): promote the splash layout and compositor | `SplashLayout`, `LogoCompositor`, `PixelRect`, `PixelSize`, `Rgb8`, `LogoPixelOrder` and their tests, moved from HelloWindow (162 source and 239 test lines today), internal | R2 | 170 | 0 | 240 | ~420 |
| R3b feat(runtime): time the splash on presented frames | `SplashTimeline` with section 5's changes, `SplashStatistics`, their tests (186 test lines today, 133 + 53, rewritten for the changes) | R3a | 200 | 0 | 300 | ~500 |
| R3c feat(runtime): decode PNG logos within fixed limits | The internal `PngDecoder` and every rule of section 5's table | R2; #68 (the trailing-data check needs .NET 11) | 320 | 0 | 330 | ~650 |
| R3d feat(runtime): add splash logos and embed the BRUTAL logo | `SplashLogo` (`FromPng`, `FromRgba`), the embedded logo and its hash test | R3c | 90 | 8 | 120 | ~220 |
| R3e feat(runtime): draw the splash through the render interface | `splash.slang` and its cooked SPIR-V, the internal splash renderer, its `IGpuResourceOwner` recreation, the offscreen GPU test | R3a, R3d; G9, T1, C1 | 250 | 0 | 250 | ~520 |
| R3f feat(runtime): show the splash before gameplay | `SplashOptions`, the splash phase in the loop, game logos and their caps, skipping, the `Enabled = false` warning | R3b, R3e, R1e | 220 | 15 | 260 | ~500 |
| R4a feat(runtime): write crash reports | The internal report writer: sections, guarded building, the text format | R1d | 220 | 0 | 250 | ~470 |
| R4b feat(runtime): catch crashes at the host boundary | `CrashReportOptions`, the boundary catch and safety rule, guarded write, retention and message box, the other-thread handler | R4a, R1f, R1h | 200 | 12 | 300 | ~510 |
| R5 feat(runtime): install the debug overlay in development builds | `EngineOptions.DebugOverlay`, `DebugOverlayModule`, the release-build trimming check (section 9) | R1e; O1 (and O3 for the panels' inputs) | 120 | 5 | 120 | ~250 |

Order: the Runtime issues share one project and its `PublicAPI.Unshipped.txt`, so they run one at a time: R2, R1b, R1c, R1d, then R1e, R1f, R1g and R1h as their other blockers land, interleaved with R3a, R3b, R3c and R3d (which need only the project), then R3e, R3f, R4a, R4b and R5. R1a is a different project and can run beside R2. S1 (HelloWindow on Runtime) needs R3f and R1g; S2 (SpriteStress) needs R1f.

## 13. Default modules

From M2 the Runtime installs three defaults, as the roadmap asks ([M2](../09-roadmap.md#m2-2d-essentials-03)): a game reads input, plays sound and loads assets with no setup. Audio and the asset database are services other modules may need while they start, so each is created at a host step (section 15) and driven each frame by a module; Input needs only the platform, the window and its map, so it is a module alone ([input note, default wiring](input.md#default-wiring-in-runtime)). The debug overlay stays a development-only host module (section 9).

| Default | Service created at | Module: name, `OnStartFailure`, `DependsOn` | Frame work | On `EngineContext` |
|---------|--------------------|---------------------------------------------|------------|--------------------|
| Debug overlay (development builds, section 9) | the module's `Start` | `DebugOverlay`, `Degradable`, none | `BeginFrame`, `Prepare`; its record after every module's | `InputCapture` |
| Assets | step 90, `AssetDatabase` | `Assets`, `Fatal`, none | `EndFrame`: `ProcessCompletions` | `Assets` (`AssetDatabase?`) |
| Audio | step 80, `Audio` | `Audio`, `Fatal`, none | `EndFrame`: `Update`, after every other module's `EndFrame` | `Audio` (`IAudioEngine`) |
| Input | the module's `Start` | `Input`, `Fatal`, `["Assets"]` when its map comes from the database | `BeginFrame`; `BeginFixedStep` before each `FixedUpdate` run (section 4) | `Input` (`InputService?`), `InputCapture` |

- **Order.** At the `Modules` step the host adds `DebugOverlay` (when installed), then `Assets`, `Audio` and `Input` (each only when it is on), then calls `IGame.ConfigureModules`. Ties keep registration order (section 3), so the defaults start before every game module, in this order, and Input's `BeginFrame` runs after the overlay's, as Input's capture needs. Game modules therefore start after the defaults and may use `context.Input`, `Audio` and `Assets` in their own `Start` with no `DependsOn`; the database and the audio engine exist from their steps anyway.
- **The modules are internal** (`AssetsModule`, `AudioModule`, `InputModule` in `BrutalEngine.Runtime.Internal`, like `DebugOverlayModule`). Their names are public facts: a game's `DependsOn` may name them and `ModuleRegistry.Statuses` lists them. The services are reached through `EngineContext`, never `Modules.Get<T>`.
- **Allocation.** Each default keeps the steady-frame rule of section 4: its per-frame calls allocate nothing in a steady frame by their notes ([input](input.md#10-threading-ownership-allocation-and-failures), [assets](assets.md#10-threading-ownership-and-allocation), [audio](audio.md#9-memory-and-ownership)), and the module marks a frame non-steady when its call did load-time work, as below. A failed audio device retry allocates its error message, and the Audio module marks that frame non-steady through `Statistics.DeviceOpenAttempts` (the Audio module, below; not yet observed, see Not verified).

### The Assets module

- **`Start`** does nothing: step 90 created the database, its loaders and its pack. **`Stop`** does nothing: step 90's undo disposes them, after the world (section 15).
- **`EndFrame`** calls `EngineContext.Assets.ProcessCompletions()` once, on every pass of the loop: rendered frames, `NoSurface` frames, the splash and minimised iterations (the [host integration](assets.md#host-integration) rule), so completions, unloads and hot reloads never stall. It marks the frame non-steady when `Statistics.Live`, `LoadsCompleted` or `Reloads` changed across the call: completions, unloads and swaps allocate; an idle call doesn't ([assets note section 10](assets.md#10-threading-ownership-and-allocation)).

### The Audio module

- **`Start`**: when `AudioModuleOptions.MixerSetup` is set, it reads that file through `EngineContext.Files` (after step 90, so in a release build `res://` already serves the game's pack, with loose files as the fallback), parses it with `AudioMixerSetup.FromJson` and calls `ApplySetup(setup, CustomEffects)`. A failure at any of the three is logged at `Warning`, "Mixer setup <path> not applied: <error> (continuing with the default setup)", and recorded in `Degradations` as `HostFailure(Modules, error)`; the module still starts, because audio is degradable. **`Stop`** does nothing: step 80's undo disposes the engine.
- **`EndFrame`** calls `EngineContext.Audio.Update()`. The host calls it after every other module's `EndFrame`, on every pass of the loop (the splash and minimised iterations included), so commands from this frame's schedules and from every module's `EndFrame` reach the mixer in the same frame, and device polls never stop ([audio note section 8](audio.md#8-host-integration)). It marks the frame non-steady when `Statistics.DeviceChanges` or `Statistics.DeviceOpenAttempts` changed: the `Update` that handles a device change, or that tried to open a device, allocates ([audio note section 9](audio.md#9-memory-and-ownership)).
- With `AudioModuleOptions.DriveEachFrame` false the host adds no Audio module; the engine still exists, and the game calls `Update` once per frame itself.

### The Input module

**`Start`**, in this order:

1. **The loader.** With a database (`EngineContext.Assets` set) whose `HasLoader` reports the input-map kind free, it registers `new InputMapLoader()` (section 16 settles who does this).
2. **The map:** `InputModuleOptions.Map` when set; else `MapPath`, loaded through the database (`TryResolve`, then `LoadNow<InputMap>`; the module keeps the handle until `Stop`), where a failure fails `Start` naming the path, and `Fatal` ends start-up with exit 3; else the map the input note names for a project without one: `default`, with one context `gameplay` and no actions.
3. **The service:** `InputOptions { Map, Window = the main window's id (the default id under NoSurface), Logger, Platform }`, passed through `InputModuleOptions.Configure` when set (a null return throws `InvalidOperationException`, a crash), then `new InputService(options)`, exposed as `EngineContext.Input`.
4. **User bindings:** with `LoadUserBindings` and `user://` mounted (`UserData` didn't degrade), `UserBindingsFile.Load(input, files, UserBindingsFile.GetDefaultPath(map))`. A failure is logged at `Warning` and the game runs on the map's bindings ([input note section 5](input.md#5-rebinding-and-user-bindings)).
5. **Hot reload:** with a map from the database, it handles `Reloaded` for the map's id by calling `SetMap` with the new version, which keeps ids valid.

**`BeginFrame`** makes steps 2 and 3 of the input note's [host integration](input.md#8-host-integration): `input.BeginFrame(platform.Events, frame.Timing.Delta, context.InputCapture)`; then, unless the capture's `TextInput` is set, it starts or stops text input on the main window, when there is one, if `input.WantsTextInput` differs from `IsTextInputActive` (a failed `Result` is logged once per error kind at `Warning`); then `Rebase()` on its first frame in `Running`, so the splash's input never reaches gameplay. The loop's minimised iterations call it with a zero delta, so every pumped batch reaches the service and `MarkBatchesSkipped` is never needed.

**Per fixed step** the loop calls `input.BeginFixedStep()` right before each `FixedUpdate` run (section 4), while the module is `Started`; no system is needed, and every `FixedUpdate` system reads a latched `Fixed` view. **`Stop`** detaches the `Reloaded` handler, releases the map's handle and clears `EngineContext.Input`.

### The overlay's capture

At the end of each of its `BeginFrame` calls, the overlay module converts its internal `Capture` (`src/BrutalEngine.Runtime/Internal/DebugOverlayModule.cs:78`) and the overlay's `ToggleKey` (a `Scancode?`, `src/BrutalEngine.DebugOverlay/PublicAPI.Unshipped.txt:10`) into Input's `InputCapture(Keyboard, Mouse, TextInput, ReservedKey: ToggleKey ?? Scancode.Unknown)` and stores it as `EngineContext.InputCapture` for that frame. Without an overlay (release builds, `DebugOverlay` false, `NoSurface`, a degraded overlay) and outside `Running`, where the overlay makes no call (section 9), it is `InputCapture.None`. The conversion is Runtime's, so no DebugOverlay type reaches Input or survives a release build ([input note, the overlay's capture](input.md#the-debug-overlays-capture)). The default Input module applies it; a game that drives its own `InputService` reads it from the context.

## 14. Keeping, configuring, replacing and removing the defaults

### Options

```csharp
public sealed record InputModuleOptions               // EngineOptions.Input; null removes the default Input module
{
    public InputMap? Map { get; init; }                // set: used as is
    public VfsPath? MapPath { get; init; }             // a res:// input map loaded through the database when Map is null
    public bool LoadUserBindings { get; init; } = true;
    public Func<InputOptions, InputOptions>? Configure { get; init; }   // once, at Start: players, contexts, extensions
}

public sealed record AudioModuleOptions               // EngineOptions.Audio
{
    public bool? Silent { get; init; }                 // null: silent when headless with no audio factory; true: no backend
    public string? Driver { get; init; }               // the default backend's SDL_AUDIO_DRIVER hint; null or 1..64 chars
    public VfsPath? MixerSetup { get; init; }          // a res:// mixer setup applied at the module's Start; null: Default
    public IReadOnlyDictionary<string, Func<IAudioEffect>>? CustomEffects { get; init; }   // for MixerSetup's custom slots
    public bool DriveEachFrame { get; init; } = true;  // false: no Audio module; the game calls Update itself
    public Func<AudioEngineOptions, AudioEngineOptions>? Configure { get; init; }   // voices, streams, rate, device, buffer
}

public sealed record AssetsModuleOptions              // EngineOptions.Assets; null turns the default database off
{
    public AssetDatabase? Database { get; init; }      // borrowed: used as is, never disposed; null: step 90 creates one
    public Func<AssetDatabaseOptions, AssetDatabaseOptions>? Configure { get; init; }   // workers, bounds, budgets, development
}
```

`InputModuleOptions` is the input note's record ([default wiring](input.md#default-wiring-in-runtime)) plus `MapPath`, the member that carries the project's `input.defaultMap` (section 16). The three records are immutable and thread-safe like every options record (section 10). Each `Configure` runs once, on the main thread, at its step or `Start`, so the hot-path rules don't apply to it; a null return throws `InvalidOperationException`, which ends the run as a crash because something has started.

**Validation**, with the other option checks before anything starts (section 1), each an `ArgumentException` naming the option: `Input.MapPath` or `Audio.MixerSetup` that isn't a `res://` path; `Input.Map` and `Input.MapPath` both set; `Input.MapPath` with `Assets` null (the map can only come from the database; the message says to set `Input.Map` or turn the database on); an `Audio.Driver` that is empty, longer than 64 characters or holds a control character; `Audio.Silent` true with an audio factory in `Backends`; both `Backends.CreateAudioBackend` and `CreateAudioEngine`; `Assets.Database` with `Assets.Configure` (the database's options are already fixed).

### Per default

| Default | Keep (level 1) | Configure (level 2) | Replace (level 4) | Remove |
|---------|----------------|---------------------|-------------------|--------|
| Input | the project's map through `MapPath`, the player's saved bindings, the overlay's capture | `Input = new() { Map = ..., Configure = o => o with { Players = 2 } }`; `LoadUserBindings` | `Input = null` and the game's own module ([a game's own input module](input.md#a-games-own-input-module)), or the game's own system over `Platform.Events` | `Input = null` |
| Audio | an SDL3 device, or a silent engine when there is none | `Audio = new() { MixerSetup = ..., Configure = o => o with { MaxVoices = 128, DeviceName = ... } }`; `Driver` | `Backends.CreateAudioBackend` (another device backend, such as `OfflineAudioBackend`) or `Backends.CreateAudioEngine` (another `IAudioEngine`) | `Audio = new() { Silent = true }`: no backend and no SDL audio; `DriveEachFrame = false` removes only the module |
| Assets | a database over `res://`: sources through the game's importer in development builds (when the game sets `AssetImporterFactory`), `game.bepack` in release builds | `Assets = new() { Configure = o => o with { WorkerCount = 2 } }`; `AssetImporterFactory` | `Assets = new() { Database = mine }`, or `Assets = null` and the game's own module ([the assets note's example](assets.md#default-wiring)) | `Assets = null` |

The audio engine can't be removed, only silenced: the audio note promises that `EngineContext.Audio` is never null, so game code and the audio loaders need no checks ([audio note section 8](audio.md#8-host-integration)). A silent engine still mixes in `Update`; a dedicated server that wants no mixing at all also sets `DriveEachFrame = false` and never calls `Update`.

### Dependants of a removed default

| Removed | What depends on it | Then |
|---------|--------------------|------|
| Input (`Input = null`) | the overlay; `EngineContext.InputCapture`; the database's input-map loader; ADR-0023's script layer | The overlay reads platform events itself and doesn't need Input. `InputCapture` is still the overlay's, for the game's own service. No `InputMapLoader` is registered: a game that loads maps through the database registers it (section 16). `EngineContext.Input` is null, and the script layer's input property (M3) sees no service; the script note decides what it does then |
| The overlay (release builds, `DebugOverlay` false, `NoSurface`) | Input's capture | `InputCapture.None`: nothing captured |
| Audio's device (`Silent = true`, or degraded) | the game's sound calls; the audio loaders | Nothing changes for them: the engine accepts every call and plays silently |
| Audio's module (`DriveEachFrame = false`) | voices, events, device polls | They wait for the game's `Update`; commands stay staged until then (audio note, Editor needs) |
| Assets (`Assets = null`) | Input's `MapPath`; the importer factory; the loaders; the release pack; Audio's `MixerSetup` | `MapPath` is an options error (above). `AssetImporterFactory` is never called. No loader is registered and no pack is opened. `MixerSetup` still reads through `res://`, which then holds no pack, so in a release build the file must be a loose file in the application directory |
| Assets, borrowed (`Database` set) | the importer factory; the release pack | Not used: the database's owner set its importer and mounted its packs. The host registers only the loaders it finds missing |

## 15. Steps 80 and 90

Both run after `GraphicsDevice` (70) and before `World` (95), in the docs/03 order ([Architecture 3.2](../03-architecture.md#lifecycle)), and are undone in reverse by the partial-teardown rule (section 2): a failure at 90 disposes the audio engine before the device.

### Step 80: the audio engine

1. **Options.** `AudioEngineOptions { Logger, Allocator = the engine allocator (tracked when the leak check is on), TimeProvider = IPlatform.Clock }`, then `Audio.Configure`. The platform's clock keeps a silent engine deterministic under the headless host's `ManualTimeProvider`.
2. **Silent** when `Audio.Silent` is true, or null with `Headless` not `None` and no audio factory in `Backends` (a headless or `NoSurface` run has nobody listening, and a factory is an explicit choice): `AudioEngine.Create(null, options)`, logged at `Information` ("Audio is silent: requested"). That is a choice, not a degradation.
3. **A replacement engine:** with `Backends.CreateAudioEngine`, the engine is its result.
4. **The backend** otherwise: `Backends.CreateAudioBackend(logger)`, or by default `SdlAudioBackend.Create(new SdlAudioBackendOptions { Logger = logger, Driver = Audio.Driver })`, then `AudioEngine.Create(backend, options)`.
5. **Degrading.** A factory or backend that returns a failure, or an engine whose `DeviceStatus` is `Silent` right after `Create` (its device didn't open), degrades the step: a `Warning`, "Audio device unavailable (continuing without audio): <error>", and `HostFailure(Audio, error)` in `Degradations`, where the error is the factory's or the backend's, or an `Unavailable` error for a device that didn't open. After a failed factory or backend the host creates a silent engine (`AudioEngine.Create(null, options)`). An engine with no device is kept with its backend, because it retries the device every 2 s ([audio note section 7](audio.md#7-device-change-and-loss)): sound starts when a device appears. Either way `EngineContext.Audio` is an engine. An exception from a factory is game code failing: a crash (section 6).
6. **Undo** (teardown, after the asset database): the engine's `Dispose`, then the backend's `Dispose` when the host created it. An engine from `CreateAudioEngine` is the run's too, and the host disposes it.

**Order with the platform.** The audio step runs after `Platform` (40) and is undone before it. SDL counts subsystem references, so the default backend works with or without the platform's video subsystem ([audio note section 6](audio.md#6-audiosdl3)), and disposing the engine and backend first keeps the platform's SDL teardown last, as the audio note requires. After a `TimedOut` GPU loss (section 4) both are still disposed normally: neither touches the GPU.

### Step 90: the asset database

Skipped when `EngineOptions.Assets` is null.

1. **A borrowed database** (`Assets.Database`): the host uses it as it is and goes to the loaders (4). No importer, no pack.
2. **The importer:** in a development build (`RuntimeFeatures.IsDevelopmentBuild`) the host calls `AssetImporterFactory(logger, root)`, where `root` is the absolute folder mounted as `res://` (`ContentDirectory`, else `IPlatform.BaseDirectory`), before it creates the database ([asset pipeline note, handing the importer to the host](asset-pipeline.md#handing-the-importer-to-the-host)). In a release build it never calls it. No factory, or a null result, means no development mode. An exception from it is a crash.
3. **The database:** `AssetDatabaseOptions { Files, Logger, Graphics (null under NoSurface), Importer, Development = new() { WatchDirectory = the importer is set ? root : null }, Clock = IPlatform.Clock }`, then `Assets.Configure`, then `AssetDatabase.Create`. A failed `Result` fails the step: fatal, exit 3, "The asset database couldn't start: <error>". Without development mode the host then probes `res://game.bepack` ([packs the publish step writes](asset-pipeline.md#packs-the-publish-step-writes)). When it exists the host opens it (`AssetPack.Open`), mounts it into the database (`MountPack`), and replaces the `res://` mount with an `AssetPackFileSystem` over that pack whose fallback is a `DirectoryFileSystem` over `root` (`Unmount("res")`, then `Mount("res", ...)`, as [packs under `res://`](assets.md#packs-under-res) gives it). A pack that won't open or mount is fatal like a failed `Create`; no pack is logged at `Information` and the run continues with an empty catalogue.
4. **Loaders**, each only when `HasLoader` reports its kind free: `TextureLoader(device)` when there is a device, and `AudioClipLoader(the engine allocator)` and `AudioStreamLoader()`. Step 80 always leaves an engine, a silent one included, so the audio loaders are always registered and clips load and play silently. That is how this note reads the assets note's "when the audio device started". The `InputMapLoader` is the Input module's (section 13).
5. **Undo** (teardown, after the world and before the audio engine), in this order: a created database is disposed, then the importer when it is `IDisposable`; then, when step 90 remounted `res://`, the host restores `res://` before it disposes the pack: `Unmount("res")`, then `Mount("res", ...)` with the `DirectoryFileSystem` over `root` that `res://` held before (the `UserData` step's), so no mount is left over a disposed pack. That follows the asset database note's rule for packs: "The caller disposes a pack after unmounting it from every database and file system" ([reading packs](assets.md#reading-packs)). Last, the pack is disposed. A partial undo of the step itself follows the same order for what it got to: a database created before a pack failed to open or mount is disposed, and a remount that happened is restored before the pack goes. A borrowed database isn't touched. Its loaders stay registered: they are engine types, and ADR-0021's rebuild covers only registries holding game types. After a `TimedOut` GPU loss a created database is disposed normally. Its texture releases only queue `Destroy` (`docs/design/graphics.md:66`), which stays valid on a lost device (section 4).

The audio engine's native memory and the clips' PCM (`AudioClipLoader`'s allocator) come from the engine allocator, so the leak check (section 2) runs after the database and the engine are disposed: after the device with a surface, and after the audio engine without one.

### Runs without an audio device: tests and servers

- **`NoSurface` and `Offscreen` runs** default to a silent engine (step 80's rule 2): servers, simulation tests and CI's headless samples open no audio device and log no degradation. A run with a window and no device degrades, and says so once.
- **The headless host** (section 8) forces `Silent = true` unless its options name a backend. Tests then never touch SDL audio, run in parallel and stay deterministic: the silent engine's clock is the fake platform's `ManualTimeProvider`. A test that checks mixed output passes an `OfflineAudioBackend` and pulls frames itself ([audio note section 2](audio.md#2-the-backend-interface)).
- **A host without the SDL platform** (a custom `CreatePlatform`) still gets the SDL audio backend by default: SDL's audio subsystem doesn't need the platform's. Two runs in one process that both use the default SDL audio backend at the same time aren't designed here. The one-host-per-process count (section 1) covers only the default SDL platform; M3's editor keeps one audio engine for its session (section 18).

## 16. Requirements from the M2 notes

Every Runtime requirement the merged M2 notes state, with where this note answers it. The ids are this table's.

| Id | Requested by | Requirement | Type or member | Lives in |
|----|--------------|-------------|----------------|----------|
| IN-1 | [input, default wiring](input.md#default-wiring-in-runtime), item 1 | A default Input module after the overlay's and before the game's | internal `InputModule`, named `Input`, `Fatal`, `DependsOn` `["Assets"]` with a map from the database | Runtime; section 13 |
| IN-2 | [input, default wiring](input.md#default-wiring-in-runtime), item 1 | `Start` builds the service's options, applies `Configure`, loads the player's bindings | `InputOptions`, `InputModuleOptions.Configure`, `UserBindingsFile` | `InputModule.Start`; section 13 |
| IN-3 | [input, default wiring](input.md#default-wiring-in-runtime), item 2 | Per frame: the batch with the overlay's capture, text input, `Rebase` on the first `Running` frame; `SetMap` when the map reloads | `InputModule.BeginFrame`, `Rebase`, `SetMap` | section 13 |
| IN-4 | [input, default wiring](input.md#default-wiring-in-runtime), item 3 | The step call before each fixed step | `InputService.BeginFixedStep` before each `FixedUpdate` run | the loop; sections 4 and 13 |
| IN-5 | [input, default wiring](input.md#default-wiring-in-runtime), item 4 | The service on the context | `EngineContext.Input` (`InputService?`) | `EngineContext`; section 2 |
| IN-6 | [input, the overlay's capture](input.md#the-debug-overlays-capture) | The overlay's capture flows to Input and to games with their own service | `EngineContext.InputCapture` (`InputCapture`), `InputCapture.None` without an overlay | `EngineContext`, `DebugOverlayModule`; section 13 |
| IN-7 | [input, default wiring](input.md#default-wiring-in-runtime), item 5 | The options record; null removes the module | `EngineOptions.Input` (`InputModuleOptions?`) | `EngineOptions`; section 14 |
| IN-8 | [input, default wiring](input.md#default-wiring-in-runtime), Configure | The project names the default map; an empty map otherwise | `InputModuleOptions.MapPath`, filled from `input.defaultMap` | section 14; `CreateEngineOptions` (a follow-up) |
| IN-9 | [input, the input-map asset](input.md#9-the-input-map-asset) | Someone registers `InputMapLoader` with the database | `InputMapLoader`, registered by `InputModule.Start` | below |
| IN-10 | [input, host integration](input.md#8-host-integration) | Every pumped batch reaches `BeginFrame` before the next pump, minimised and splash frames included | the loop's module calls | section 4 (unchanged); section 13 |
| AD-1 | [assets, default wiring](assets.md#default-wiring), point 1 | Step 90 after the device and step 80, before `Modules`; fatal; undone after the modules and before the device and audio | `HostStep.AssetDatabase` (90) | section 15 |
| AD-2 | [assets, default wiring](assets.md#default-wiring), point 2 | Loaders for what the host started, only when free | `TextureLoader`, `AudioClipLoader`, `AudioStreamLoader`, `HasLoader` | step 90; section 15 |
| AD-3 | [assets, default wiring](assets.md#default-wiring), point 3 | Development builds: the importer and the watched folder | `AssetDatabaseOptions.Importer`, `AssetDevelopmentOptions.WatchDirectory` | step 90; section 15 |
| AD-4 | [assets, default wiring](assets.md#default-wiring), point 4 | Release builds: mount the packs and remount `res://` over them | `AssetPack`, `MountPack`, `AssetPackFileSystem` | step 90; section 15 |
| AD-5 | [assets, default wiring](assets.md#default-wiring), point 5 | The database on the context, null when off | `EngineContext.Assets` (`AssetDatabase?`) | `EngineContext`; section 2 |
| AD-6 | [assets, default wiring](assets.md#default-wiring), point 6 | `ProcessCompletions` once per pass of the loop, after submit | `AssetsModule.EndFrame` | section 13 |
| AD-7 | [assets, default wiring](assets.md#default-wiring), point 7 | An options hook over the options the host built | `AssetsModuleOptions.Configure`, `Func<AssetDatabaseOptions, AssetDatabaseOptions>` | section 14 |
| AD-8 | [assets, default wiring](assets.md#default-wiring), point 8 | A switch to turn it off; a database passed in, used, never disposed, given only missing loaders | `EngineOptions.Assets` null; `AssetsModuleOptions.Database` | sections 14 and 15 |
| AP-1 | [asset pipeline, handing the importer to the host](asset-pipeline.md#handing-the-importer-to-the-host) | An importer factory step 90 calls with the logger and the absolute assets folder; null means no development mode | `EngineOptions.AssetImporterFactory`, `Func<Logger, string, IAssetImporter?>?` | `EngineOptions`; section 15 |
| AP-2 | [asset pipeline, handing the importer to the host](asset-pipeline.md#handing-the-importer-to-the-host) | Dispose what the factory returned, after the database | step 90's undo, when the importer is `IDisposable` | section 15 |
| AP-3 | [asset pipeline, packs the publish step writes](asset-pipeline.md#packs-the-publish-step-writes) | Open the one M2 pack when it exists | `res://game.bepack` | step 90; section 15 |
| AU-1 | [audio, host integration](audio.md#8-host-integration), item 1 | Step 80 after the device and before step 90: a backend from a factory (default SDL3 with the driver), then the engine | `HostStep.Audio` (80), `SdlAudioBackend.Create`, `AudioEngine.Create` | section 15 |
| AU-2 | [audio, host integration](audio.md#8-host-integration), item 1 | A backend failure or an unopened device degrades to a silent engine | `Warning` "continuing without audio", `HostFailure` in `Degradations` | step 80; section 15 |
| AU-3 | [audio, host integration](audio.md#8-host-integration), item 1 | `NoSurface` runs and the headless host default to silent | `AudioModuleOptions.Silent` null; `HeadlessHostOptions.AudioBackend` | sections 8 and 15 |
| AU-4 | [audio, host integration](audio.md#8-host-integration), item 2 | `Update` from the default Audio module's `EndFrame`, on every loop path | `AudioModule.EndFrame` | sections 3 and 13 |
| AU-5 | [audio, host integration](audio.md#8-host-integration), item 3 | Shutdown in reverse: modules, database, engine, backend, then device, window, platform | step 80's undo | sections 2 and 15 |
| AU-6 | [audio, host integration](audio.md#8-host-integration), item 4 | The engine on the context | `EngineContext.Audio` (`IAudioEngine`), never null | `EngineContext`; section 2 |
| AU-7 | [audio, host integration](audio.md#8-host-integration), item 4 | An options record with the engine's values and a silent switch | `EngineOptions.Audio` (`AudioModuleOptions`): `Silent`, `Driver`, `Configure` over `AudioEngineOptions` | section 14 |
| AU-8 | [audio, host integration](audio.md#8-host-integration), item 4 | The project's mixer setup file loaded at start-up | `AudioModuleOptions.MixerSetup`, `CustomEffects` | `AudioModule.Start`; section 13 |
| AU-9 | [audio, host integration](audio.md#8-host-integration), item 5 | Replace the backend or the whole engine | `HostBackends.CreateAudioBackend`, `HostBackends.CreateAudioEngine` | sections 1, 14 and 17 |
| AU-10 | [audio, host integration](audio.md#8-host-integration), item 5 | Remove the default module; the game calls `Update` | `AudioModuleOptions.DriveEachFrame` false | section 14 |
| PJ-1 | [project, what it needs from the Runtime](project.md#what-it-needs-from-the-runtime) | A step for failures before the host starts | `HostStep.Project` (5) | `HostStep`; section 2 |
| PJ-2 | [project, what it needs from the Runtime](project.md#what-it-needs-from-the-runtime) | A fatal-error report with no `EngineOptions` or logger | an internal static method on `FatalErrorReporter` | below |
| PJ-3 | [project, what it needs from the Runtime](project.md#what-it-needs-from-the-runtime) | `--project` in the usage text for runs through `GameProject` in development builds | `UsageText`, an internal `GameHost.Execute` parameter | below |
| PJ-4 | [project, what it needs from the Runtime](project.md#what-it-needs-from-the-runtime) | The default modules and steps 80 and 90, the Input module's map from `DefaultInputMap` | `InputModuleOptions.MapPath`; sections 13 to 15 | sections 13 to 15 |
| PJ-5 | [project, schema](project.md#schema) (`version`) | The game type's assembly's informational version when the file has none | `ApplicationVersion` set by `GameProject` or the editor before `Execute`; the host's own default is unchanged | `GameProject` (the project note's P4); nothing in the host |

Two requests are build files, not host code, so they aren't rows here: Runtime's MSBuild props and targets that the project note asks for (the reserved-name excludes and input-map `AdditionalFiles`, `docs/design/project.md:46-47`, and the project-directory item, `:59`), and the publish step's cook "through Runtime's MSBuild targets" (`docs/design/asset-pipeline.md:610`). They belong to the project and publishing issues (the project note's P4 and #292), not to this revision. Apart from those, no request is left out, and none contradicts another except IN-9's, settled below.

### Who registers `InputMapLoader`

The notes disagree. The asset database note's default wiring says Input, Text and Rendering2D "register their own loaders from their default modules' `Start`" ([point 2](assets.md#default-wiring)). Its loader section says "the game or host registers it" ([section 4](assets.md#4-the-loader-contract-and-the-import-seam)), and the input note says "The game registers it with the database" ([section 9](input.md#9-the-input-map-asset)).

**Decision (this note):** the default Input module registers `InputMapLoader` from its `Start` whenever the database exists and its kind is free (section 13, step 1). A game that removes the default module, and still loads input maps through the database, registers it itself. The two readings agree once said this way: the default module is the host's code, and Input itself stays host-agnostic with no reference to Runtime. The database must hold the loader before the module loads `MapPath`, so no other order works. Text and Rendering2D aren't M2 defaults (the roadmap's list is Input, Audio and Assets), so until the Runtime installs them the game registers their loaders, as their notes' game-side modules do. The edits this needs, each one line, are in [Follow-ups](#follow-ups).

### Failures before the options exist

The project note's steps 1 and 2 fail before any `EngineOptions` or logger exists, so `FatalErrorReporter`, which takes the run's options (`src/BrutalEngine.Runtime/Internal/FatalErrorReporter.cs:15-20` gives its rule), can't report them. Runtime adds an internal static method to it, `ReportBeforeOptions`, for `GameProject`:

```csharp
// FatalErrorReporter (internal) gains: internal static void ReportBeforeOptions(PreOptionsFailure failure);
internal readonly record struct PreOptionsFailure(
    string Title,                                   // "<name> failed to start", or "<assembly> failed to start"
    string Message,
    IReadOnlyList<string> Arguments,                // the process arguments, for --headless and --no-graphics
    Func<string, string, bool>? ShowFatalError,     // null: SdlPlatform.TryShowFatalError
    TextWriter? StandardError);                     // null: Console.Error
```

It writes the message to standard error, then shows the box, unless the `CI` environment variable is set (non-empty, as the reporter's rule has it) or `Arguments` holds `--headless` or `--no-graphics`. A box that returns false or throws is ignored after a line on standard error: there is no logger. The project note picks the title. `GameProject` then returns `HostRunResult { ExitCode = StartupFailed, Failure = new HostFailure(HostStep.Project, error) }`. Its usage errors never come here: they print and return 64 with no box, as the host's own do (`src/BrutalEngine.Runtime/GameHost.cs:208-217`).

**`--project` in the usage text.** `UsageText` gains the line for `--project <dir>`. `GameHost`'s internal `Execute` overload takes a flag that adds it, and `GameProject` sets the flag in development builds, so the host's usage errors in a `GameProject` run list the option too. `GameHost.Run` and `Execute` print the text without it.

## 17. Backend extension points

| Kind | Public extension point | Chosen through | Default | Internal |
|------|------------------------|----------------|---------|----------|
| Platform | `IPlatform`, `IWindow`, `IVulkanSurfaceSource` ([platform note](platform.md)); `IFileSystem` for mounts | `HostBackends.CreatePlatform`; `VirtualFileSystem.Mount` | `SdlPlatform.Create` | the SDL session, event translation, the BRUTAL log bridge |
| Graphics | `BrutalEngine.Graphics.Backend`: `IGraphicsBackend`, `IBackendDevice` and the `Backend*` records ([graphics note](graphics.md)) | `HostBackends.Graphics` | `VulkanBackend.Create` | everything in Graphics.Vulkan beyond `VulkanBackend.Create` and its options |
| Audio device | `BrutalEngine.Audio.Backend`: `IAudioBackend`, `IAudioDevice`, `IAudioRenderer`, `IAudioDecoder` ([audio note section 2](audio.md#2-the-backend-interface)) | `HostBackends.CreateAudioBackend` | `SdlAudioBackend.Create` | the SDL device, the decoders and the status helper ([audio note section 6](audio.md#6-audiosdl3)) |
| Audio engine | `IAudioEngine` | `HostBackends.CreateAudioEngine` | `AudioEngine.Create` | the mixer's internals |

- **Stable in 0.x** means what [ADR-0019](../adr/0019-levels-of-control.md) decision 5 says: these interfaces are public API, documented with their contracts and listed in `PublicAPI.Unshipped.txt`; they carry the same stability promise as the rest of the public API from 1.0, and until then may change in a minor release with a changelog entry. Decision 4 requires a test that runs a custom backend through `HostBackends`: the headless host's fake platform and fake graphics backend do that today, and RM2's rows add an `OfflineAudioBackend` run.
- **Not extension points:** the host's internals (`HostRun`, the default modules, `FatalErrorReporter`, the loop) and each backend's internals in the last column. A game extends the host through modules (`IEngineModule`, `IFrameModule`, `EngineModule`), the options records and `HostBackends`, which are public under the same rules.

## 18. Hosting constraints for M3

M3 makes the engine hostable: a host such as the editor starts, ticks and stops it, more than once per process, with the window, the loop and the device its own ([ADR-0020](../adr/0020-editor-before-1-0.md), decision 6). This note doesn't design that API; M2's Runtime code keeps these rules so M3 doesn't have to undo anything:

1. **No new process-wide state.** The default modules, the audio engine and the database are per-run objects reached through `EngineContext`. `GameHost`'s run count, for the default SDL platform (section 10), stays the only static state that assumes one host per process. The other static field, `RuntimeFeatures`' `_switchReads` (`src/BrutalEngine.Runtime/RuntimeFeatures.cs:59`), is a primitive test counter that any number of hosts share harmlessly. The one process-wide hook the host installs, the other-thread crash handler (section 6), is per run; how several runs share it is M3's question.
2. **No step owns `Main` or the process.** The host never reads the process's command line, calls `Environment.Exit` or changes the current directory. `GameProject` passes `args` in ([project note, section 4](project.md#4-gameprojectrun)), and the editor passes options.
3. **Each service can come from outside.** Step 90 already takes a borrowed database (section 14), the one the editor keeps for its lifetime ([assets note, Editor needs](assets.md#editor-needs)). Step 80 takes a replacement engine through `CreateAudioEngine`, which the host disposes; the editor's one engine per session ([audio note, Editor needs](audio.md#editor-needs)) needs a borrowed engine too, which M3 adds the way `AssetsModuleOptions.Database` works. Nothing in M2 may assume the host created a service, beyond disposing what it did create.
4. **Per-frame work lives in module hooks and the one per-step call**, never in the pump or in `WaitForEvents`, so a host that ticks frames itself calls the same hooks. The Input module takes the window id from the context, so the editor's Game view, with an id of its own ([input note, Editor needs](input.md#editor-needs)), works unchanged. The Assets module's `ProcessCompletions` stays inside the module, so a host that shares one database across worlds and calls it once per editor frame can leave the module out.
5. **Defaults register only engine types in services that outlive a run.** `InputMapLoader`, `TextureLoader` and the audio loaders may stay in a borrowed database. The game types the defaults hold (`Input.Configure`'s processors, `Audio.CustomEffects`) are dropped with the run's service or by `ApplySetup`, so the game's load context can unload ([ADR-0021](../adr/0021-reload-game-code.md), decision 3).

## 19. M2 issue split

Sizes are counted the way the project note counts them, from measured files on `main` ([project note, issue split](project.md#issue-split)):

- **A rule** is one check, mapping, order or failure path, counted like one check of the options validator: 16 throwing checks in 146 logic lines and 216 source lines (`src/BrutalEngine.Runtime/Internal/OptionsValidator.cs`), tested by 291 lines (`tests/BrutalEngine.Runtime.Tests/Options/OptionsValidatorTests.cs`). Per rule that is about 9.1 logic lines, 13.5 source lines and 18.2 test lines.
- **API lines:** a record is 9 lines plus 2 per property (`FrameLoopOptions`, with 2 properties, has 13 in `src/BrutalEngine.Runtime/PublicAPI.Unshipped.txt`). An init property elsewhere is 2 lines, and a getter or an enum member is 1.
- **Total** is source plus tests plus API; the gate is 300 logic lines and 1,200 in total per PR.

| Issue | Scope | Blocked by | Rules | Logic | Source | API | Tests | Est. total |
|-------|-------|------------|------:|------:|-------:|----:|------:|-----------:|
| RM1 feat(runtime): report failures before the host starts | `HostStep.Project`; `ReportBeforeOptions` (standard error, two titles, the CI rule, the `--headless` and `--no-graphics` rule, the box and its fallback, a failing box); the usage text's `--project` line and the flag that adds it: 9 rules | this note | 9 | 82 | 122 | 1 | 164 | ~287 |
| RM2 feat(runtime): start the audio engine at step 80 | `HostStep.Audio`, `AudioModuleOptions` (21), `EngineOptions.Audio` (2), the two `HostBackends` factories (4), `EngineContext.Audio` (1); the silent rule, `Silent`, the default backend with `Driver`, each factory, their exclusion, `Silent` with a factory, `Driver`'s check, `Configure` and its null, the options passed, the two degradations, the message and `Degradations` entry, the undo order, partial teardown, the headless host's `AudioBackend`, `HaltOutput` on the crash path: 18 rules | RM1; audio AU13, AU29, AU30, AS1 and AS2 | 18 | 164 | 243 | 29 | 328 | ~600 |
| RM3 feat(runtime): drive audio each frame | The Audio module: `Update` in `EndFrame`, after every other module, on every loop path; `DriveEachFrame`; `MixerSetup` read, parsed and applied with `CustomEffects`; its degradation; its path check; the non-steady mark: 9 rules | RM2; audio AU9, AU21 and AU26 | 9 | 82 | 122 | 0 | 164 | ~286 |
| RM4 feat(runtime): start the asset database at step 90 | `HostStep.AssetDatabase`, `AssetsModuleOptions` (13), `EngineOptions.Assets` and `AssetImporterFactory` (4), `EngineContext.Assets` (1); skipping, the options built, `Configure` and its null, the fatal failure, the factory in development builds only, its folder, a null importer, `WatchDirectory`, the importer's disposal, a borrowed database, `Database` with `Configure`, the three loader rows, `HasLoader`, the undo order, partial teardown: 17 rules | RM3; assets A16, A26, A28, A31, A33 and A36 | 17 | 155 | 230 | 19 | 309 | ~558 |
| RM5 feat(runtime): mount the game's pack and process asset completions | The pack probe, open and `MountPack`, the `res://` remount with its fallback and its restore before the pack is disposed, pack failures, no pack; the Assets module's `ProcessCompletions` on every loop path; its non-steady mark; disposal after a `TimedOut` loss: 9 rules | RM4; assets A12, A17, A21 and A23 | 9 | 82 | 122 | 0 | 164 | ~286 |
| RM6 feat(runtime): install Input by default | `InputModuleOptions` (17), `EngineOptions.Input` (2), `EngineContext.Input` and `InputCapture` (2); the module and its order; `Map`, `MapPath` and its failure, the empty map; the three `MapPath` checks; the loader; the options set, `Configure` and its null; user bindings and their failure; `BeginFrame` with the capture, text input, `Rebase`; `BeginFixedStep`; `SetMap` on reload; the capture's conversion and `None`; `Stop`: 22 rules | RM5; input I11 to I15, I22, I27, I31 and I32; assets A29 and A36 | 22 | 200 | 297 | 21 | 400 | ~718 |

Each row's blockers hold, through the rows they name, every row of the input, asset database and audio splits that adds an API the row calls: RM2 needs AS2's `OpenDevice` for the default backend and AU30's `HaltOutput` for the crash path, RM3 AU29's `DeviceOpenAttempts` (through RM2), RM4 A36's `HasLoader`, RM5 A23's `Statistics`, and RM6 A29's `Reloaded`, A36's `TryResolve` over pack paths and I31's `InputOptions.Platform`. RM6 therefore waits for I31, which follows the gamepad rows. The six come to about 2,700 lines, each under both gates (the largest, RM6, at 200 logic lines and about 718 in total). They share Runtime's project and `PublicAPI.Unshipped.txt`, so they run one at a time in the order above. RM1 doesn't wait for the other notes' code, so it goes first, because the project note's P4 needs it. P4 also needs RM6, since `CreateEngineOptions` fills `Input.MapPath`. RM2 adds Runtime's references to Audio and Audio.Sdl3, RM4 to Assets and RM6 to Input. The layer map needs no new edge, because a host may reference any lower layer and backends ([architecture tests](architecture-tests.md#rules)). The milestone rule does need a change: Runtime declares milestone 1 (`src/BrutalEngine.Runtime/BrutalEngine.Runtime.csproj:5`), and a library may reference only libraries of its own or an earlier milestone, so RM2, the first to reference an M2 library, raises Runtime's `BrutalEngineMilestone` to 2. The release milestone is already 2 (`src/Directory.Build.props:30`), so Runtime still packs in 0.3.0.

## Levels of control

What each level of control ([ADR-0019](../adr/0019-levels-of-control.md)) offers in the Runtime as a whole:

| Level | What it offers | Through |
|-------|----------------|---------|
| 1. Use | A game that runs with one line and finds input, audio and assets ready | `GameProject.Run<TGame>(args)` ([project note](project.md)), `GameHost.Run<TGame>(options)`; `EngineContext.Input`, `Audio`, `Assets` |
| 2. Configure | Window, graphics, loop, logging, splash, crash reports and each default's settings; the player's `engine.json` and the command line on top | `EngineOptions` and its records (sections 1, 4 to 7, 14), `engine.json`, the command line, the project file |
| 3. Extend | The game's own services, per-frame work and systems; asset kinds, importers and audio effects through the defaults | `IGame`, `Game`, `IEngineModule`, `IFrameModule`, `EngineModule`, `ModuleInfo.DependsOn` on the defaults' names, world schedules, `LoggingOptions.AdditionalSinks`; the extension points of the [input](input.md#levels-of-control), [asset database](assets.md#levels-of-control) and [audio](audio.md#levels-of-control) notes |
| 4. Replace | A default turned off and the game's own in its place; another platform, graphics or audio backend; no `GameHost` at all | section 14's options; `HostBackends` (section 17); M3's hostable engine, and until then each library without the host (the [input](input.md#a-games-own-input-module) and [asset database](assets.md#default-wiring) notes' examples, [audio section 8](audio.md#8-host-integration)) |

The extension points are those public members, under the usual API rules ([ADR-0019](../adr/0019-levels-of-control.md), decision 3). Everything else in the host is internal (section 17).

## Editor needs

What the editor needs from the Runtime as a whole ([ADR-0020](../adr/0020-editor-before-1-0.md); docs/08 rule 2):

- **Saved data:** none of its own. `engine.json` is the player's (section 1), the project file is the [project note's](project.md), and input maps, mixer setups and assets are their notes'.
- **Edited live:** `EngineOptions` are read once per run, so a settings change applies to the next Play. Within a run, assets hot-reload through the Assets module's `ProcessCompletions`, and the input map through `SetMap` (section 13).
- **Inside a host it doesn't own:** play runs in the editor's process ([ADR-0020](../adr/0020-editor-before-1-0.md), decision 2), so the editor needs the hostable engine of M3 and the constraints of section 18: no process-wide state, services it can lend (one database, one audio engine), frame work in hooks it can call, and a window id it chooses.
- **Game-code reload** ([ADR-0021](../adr/0021-reload-game-code.md)): the module registry, the world and the defaults' services are per run, and the defaults keep no game type beyond the run (section 18, rule 5).
- **Errors in plain language:** fatal failures and degradations are `HostFailure` values with the step and a user-facing message (`HostRunResult.Failure`, `EngineContext.Degradations`), which the editor's Console shows. "Continuing without audio" and a mixer setup that didn't apply are degradations, not failures.
- **Inspection:** `ModuleRegistry.Statuses` (the defaults by name), `EngineContext.Degradations`, `FrameClock` and `LogTail` are main-thread reads.

## Failure modes

| Failure | Result |
|---------|--------|
| Invalid options; a second host in the process | `ArgumentException` / `InvalidOperationException` from `Run`, before anything starts |
| Bad command line | exit 64, usage on standard error |
| Bad `engine.json` | `Warning`, keys ignored |
| A fatal start-up step fails | `Critical` log, message box, partial teardown, exit 3 |
| A degradable step or module fails | `Warning`, `Degradations`, the run continues |
| No audio backend or device (section 15) | `Warning` "Audio device unavailable (continuing without audio)", `Degradations`, a silent engine |
| A mixer setup file that can't be read, parsed or applied (section 13) | `Warning`, `Degradations`, the default setup |
| The asset database or the game's pack fails (section 15) | `Critical` log, message box, partial teardown, exit 3 |
| The Input module's map fails to load (section 13) | the `Fatal` module fails start-up: exit 3 |
| `GameProject` fails before the host starts (section 16) | standard error, message box by the pre-options rule, exit 3 (64 for usage errors, no box) |
| Module dependency cycle or unknown name | `InvalidOperationException`, reported as a crash (70) |
| Device lost (reported) | `Recover()`; failure: crash report, normal shutdown, exit 4 |
| Device lost (`TimedOut`, a hung GPU) | crash report, no `Recover` and no device disposal (abandoned and logged), exit 4 |
| Unhandled exception on the main thread | crash report, message box, exit 70, no GPU calls; a failing report stage is skipped, never thrown |
| Unhandled exception on another thread | crash report; the runtime ends the process |
| Validation messages, leaks | exit 2, exit 4 |
| Wrong thread | `WrongThreadException` |

## Consistency with docs/03

| docs/03 says | This note | Why |
|--------------|-----------|-----|
| `BrutalEngine.Run<TGame>(options)` (3.2) | `GameHost.Run<TGame>(options)` | Section 1: a `BrutalEngine` type hides the namespace |
| Audio device and asset database in the lifecycle (3.2) | Steps 80 and 90, before `World` and `Modules` (section 15); M1 reserved them | As docs/03; the world, which docs/03 doesn't place, comes after them |
| `world.RunSchedule(Update)` only (3.2) | `PostUpdate` runs after `Update` | The world note's transform system |
| "Minimised windows skip rendering" (3.5) | Simulation pauses too | M0's behaviour; a keep-simulating option comes with networking |
| Thread checks "asserted in debug builds" (3.2) | Checked in every build | As Platform, Graphics and World |
| Crash: report, message box, exit (3.5) | No shutdown callbacks or GPU teardown after a crash | A crashed or lost device can hang them |
| Splash from M0: `SDL_LoadPNG` and a blit | Managed PNG decoding and a textured quad | Section 5: no native calls in Runtime, no blit in the render interface |
| Configure from "options, CLI args, config file" | `user://engine.json` only, applied after the platform starts | Section 1 |

## Follow-ups

Edits to other documents this revision needs, each for its owner (this note's PR changed no other file). Each is marked done where #704 applied it:

- **Done** (#704): [Input note, section 9](input.md#9-the-input-map-asset), the loader bullet: "The game registers it with the database" becomes "Runtime's default Input module registers it when the database exists and its kind is free; a game without that module registers it itself (runtime note, section 16)".
- **Done** (#704): [Asset database note, section 4](assets.md#4-the-loader-contract-and-the-import-seam), "Input's loader fits as sketched": "the game or host registers it" becomes "Runtime's default Input module registers it from its `Start` when the database exists; a game that removes that module registers it itself".
- **Done** (#704): [Asset database note, default wiring](assets.md#default-wiring), point 2: "Input, Text and Rendering2D register their own loaders from their default modules' `Start`" becomes "Input's default module registers its loader from its `Start`; Text and Rendering2D, which aren't M2 defaults, have theirs registered by the game"; and "when the audio device started" becomes "always: step 80 leaves an engine, a silent one included, in every run" (section 15, step 90's loaders).
- **Done** (#704): [Project note, schema](project.md#schema): `CreateEngineOptions` also sets `Input = new InputModuleOptions { MapPath = DefaultInputMap }` when the file names a map; and a key for the mixer setup file (for example `audio.mixerSetup`, a `res://` path) that sets `Audio.MixerSetup`. The key is deferred to M3, joining format version 2 with `startScene` (the project note's schema records the decision).
- **Done** (#704): [Project note, under `dotnet run`](project.md#under-dotnet-run) and [asset pipeline note, handing the importer to the host](asset-pipeline.md#handing-the-importer-to-the-host): the project note expects the development importer to reach the host "with no line in `Program.cs`", while the asset pipeline note has the game set `AssetImporterFactory` from Debug-only code, which a `GameProject` game does from its game type's static `Configure` hook as the publishing design (#292) proposes, keeping `Program.cs` to one line. The project and asset pipeline notes record that hook; this note needs only the factory on `EngineOptions`.
- **Done** (#704): [Asset pipeline note](asset-pipeline.md): whether `brutal-cook` packs `*.audiomixer.json` files (read by path through `res://`), or the publish step copies them as loose files. Answered: packed, by the `audio-mixer` importer ([section 3](asset-pipeline.md#3-importers)).
- **Done** (#704): [Audio note](audio.md): an engine call that stops output at once without collecting retired objects, so the crash path can silence a device (section 6): `IAudioEngine.HaltOutput()`.
- **Done** (#704): [Project note, issue split](project.md#issue-split): P4 drops `HostStep.Project` from its scope and API count; RM1 adds it (section 19).
- **Done** (#704): [Audio note](audio.md): a counter of device-open attempts (or failed opens) in `AudioStatistics`, so the Audio module can mark the frame of a failed `OpenDevice` retry non-steady (Not verified): `AudioStatistics.DeviceOpenAttempts`.
- **Done** (#704): docs/03, [3.2 lifecycle](../03-architecture.md#lifecycle): name the world's place (after the asset database) and the default modules.

## Not verified

- The M2 revision (sections 13 to 19 and the edits they cause elsewhere) was written before any Input, Audio or Assets code exists; nothing in it ran. The member names it uses from those notes are their merged sketches.
- **One degraded case of the zero-allocation rule is designed, not observed.** An engine that kept its backend but has no device retries `OpenDevice` every 2 s ([audio note section 7](audio.md#7-device-change-and-loss)), and a failed `OpenDevice` retry builds a failure message, which allocates ([audio note section 9](audio.md#9-memory-and-ownership)). `DeviceChanges` doesn't move on a failed retry, so the Audio module also watches `AudioStatistics.DeviceOpenAttempts` (section 13), which the audio note added for this; until a test of a degraded run with a failing backend shows it, the steady-frame total of such a run may still count those bytes.
- The note was written before the code, and M1 implemented it (#357 to #381, #410, #639). The splash rules it keeps were verified by M0 (`samples/HelloWindow/README.md` at `2cf5dfc`) and now run on the host, in HelloWindow (#383) and SpriteStress; its drawing path is proven by R3e's GPU test (#378). The host's GPU paths ran on a real GPU (RTX 2070 SUPER) under Linux only; under Windows they run in CI, on lavapipe.
- `[FeatureSwitchDefinition]` removing the overlay branch under NativeAOT is observed: CI's Vulkan smoke job fails on Windows and Linux if HelloWindow's release NativeAOT map names a `BrutalEngine.DebugOverlay` type (R5, #410).
- `VulkanBackend.Create` and `VulkanBackendOptions` are the backend's public entry point as merged (#122); the shutdown and device-loss behaviour is cited from `docs/design/graphics-vulkan.md`, where its "Not verified" section says what ran.
- The time from queueing a present to its display isn't observable through the render interface; the splash's margin for it is one frame (section 5).
- That zlib's end-of-stream check (Adler-32) is reached by reading `ZLibStream` to its end is zlib's documented behaviour; R3c's corrupted-checksum rows in `PngDecoderTests` prove it (#376).
- Windows and Linux are the tested targets in M1. macOS keeps its code paths (the main-thread rule, the bundled loader) but is unverified: nothing ran there.
