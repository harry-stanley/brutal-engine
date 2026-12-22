using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Tests.Rendering;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.Runtime.Tests.Config;

/// <summary>
/// Runs the real host through <see cref="GameHost"/> (so the command line is parsed) with a window and the fake backend of
/// a <see cref="GraphicsHarness"/>, two suitable adapters, and the player's <c>engine.json</c> written into the fake
/// platform's user data directory before the host reads it. <see cref="Effective"/> describes what each receiver got.
/// </summary>
internal sealed class ConfigFixture : IDisposable
{
    private readonly GraphicsHarness _harness;
    private PresentMode? _presentMode;
    private LogLevel _runtimeLevel = LogLevel.None;
    private LogLevel _gameLevel = LogLevel.None;

    /// <summary>Creates the harness, whose platform gets the file before the host reads it.</summary>
    /// <param name="contents">The file's text, written as UTF-8 without a byte order mark; <see langword="null"/> for none.</param>
    /// <param name="directory">Puts a directory where the file goes, so it can't be read.</param>
    /// <param name="setup">Runs on the platform after the file is written.</param>
    /// <param name="bytes">The file's bytes, written as they are, instead of <paramref name="contents"/>.</param>
    public ConfigFixture(string? contents, bool directory = false, Action<FakePlatform>? setup = null, byte[]? bytes = null)
    {
        byte[]? file = bytes ?? (contents is null ? null : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(contents));
        _harness = new GraphicsHarness { Setup = platform => Prepare(platform, file, directory, setup) };
        _harness.Backend.Script.Adapters.Add(FakeBackendScript.CreateAdapter(1));
        _harness.Backend.Script.SwapchainInfo = request =>
        {
            _presentMode = request.Options.PresentMode;
            return FakeBackendScript.DefaultSwapchainInfo(request);
        };
    }

    public GraphicsHarness Harness => _harness;

    public HostRunResult? Result { get; private set; }

    /// <summary>
    /// Options from code that differ from every value a row's file sets: 1024x768 borderless, adapter 1, mailbox,
    /// validation on, minimum level Error.
    /// </summary>
    public static EngineOptions ProfileA(EngineOptions options) => options with
    {
        Window = options.Window with { ContentSize = new WindowSize(1024, 768), Mode = WindowMode.BorderlessFullscreen },
        Graphics = options.Graphics with { Adapter = AdapterSelection.ByIndex(1), PresentMode = PresentMode.Mailbox, Validation = true },
        Logging = options.Logging with { MinimumLevel = LogLevel.Error },
    };

    /// <summary>The defaults, with validation off: 1280x720 windowed, adapter auto (0), FIFO, minimum level Information.</summary>
    public static EngineOptions ProfileB(EngineOptions options) => options with
    {
        Graphics = options.Graphics with { Validation = false },
    };

    /// <summary>Runs the host with options from code (the harness's, changed by <paramref name="profile"/>) and a command line.</summary>
    public HostRunResult Run(Func<EngineOptions, EngineOptions> profile, params string[] commandLine)
    {
        EngineOptions options = profile(_harness.Options()) with { CommandLine = commandLine };
        var game = new GraphicsGame(_harness)
        {
            OnInitialize = context =>
            {
                // "Runtime" exists from the Logging step, before the file is read; "Game" is created after.
                _runtimeLevel = LowestEnabled(context.Logger.CreateCategory("Runtime"));
                _gameLevel = LowestEnabled(context.Logger.CreateCategory("Game"));
                return Core.Result.Success;
            },
        };
        Result = GameHost.Execute(game, options);
        return Result;
    }

    /// <summary>
    /// What the receivers got: the window's content size and mode, the device's adapter and validation, the swapchain's
    /// present mode, and the lowest level enabled for the host's category and for a category created after start-up.
    /// </summary>
    public string Effective()
    {
        WindowOptions window = _harness.WindowOptions!;
        FakeBackendDevice device = _harness.Backend.LastDevice!;
        return $"{window.ContentSize.Width}x{window.ContentSize.Height} {window.Mode} adapter{device.Adapter.Index} {_presentMode} validation:{device.Request.Validation} {_runtimeLevel}/{_gameLevel}";
    }

    /// <summary>
    /// The log tail's entries at <see cref="LogLevel.Warning"/> and above, as "Level Category Message", without the
    /// warning that the harness's splash opt-out logs.
    /// </summary>
    public List<string> Warnings() =>
        GraphicsHarness.LogLines(_harness.Context!.LogTail).Where(line => !line.StartsWith("Trace", StringComparison.Ordinal)
            && !line.StartsWith("Debug", StringComparison.Ordinal) && !line.StartsWith("Information", StringComparison.Ordinal)
            && !line.StartsWith("Warning Runtime The splash is turned off", StringComparison.Ordinal)).ToList();

    public void Dispose() => _harness.Dispose();

    private static LogLevel LowestEnabled(LogCategory category)
    {
        for (int level = (int)LogLevel.Trace; level < (int)LogLevel.None; level++)
        {
            if (category.IsEnabled((LogLevel)level))
            {
                return (LogLevel)level;
            }
        }

        return LogLevel.None;
    }

    private static void Prepare(FakePlatform platform, byte[]? contents, bool directory, Action<FakePlatform>? setup)
    {
        string path = Path.Join(platform.GetUserDataDirectory().Value, "engine.json");
        if (directory)
        {
            _ = Directory.CreateDirectory(path);
        }
        else if (contents is not null)
        {
            File.WriteAllBytes(path, contents);
        }

        setup?.Invoke(platform);
    }
}
