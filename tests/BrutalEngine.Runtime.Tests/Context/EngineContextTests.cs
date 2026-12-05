using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime.Tests.Modules;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Context;

public sealed class EngineContextTests
{
    [Fact]
    public void Constructor_KeepsEveryService()
    {
        // A real device over the fake backend, a window stub and a non-null swapchain handle, so a getter that returns
        // null or default fails.
        using Logger deviceLogger = new(new LoggerOptions { Sinks = [] });
        using GraphicsDevice device = GraphicsDevice.Create(
            new FakeGraphicsBackend(new FakeBackendScript()),
            new GraphicsDeviceOptions { Logger = deviceLogger }).Value;
        StubWindow window = new();

        // SwapchainHandle's constructor is internal to Graphics; the handle is a single Core Handle, so a bit cast makes one.
        SwapchainHandle swapchain = Unsafe.BitCast<Handle, SwapchainHandle>(new Handle(3, 5));
        using ContextFixture fixture = new(window, device, swapchain);
        EngineContext context = fixture.Context;

        Assert.Same(fixture.Options, context.Options);
        Assert.Same(fixture.Logger, context.Logger);
        Assert.Same(fixture.Platform, context.Platform);
        Assert.Same(window, context.Window);
        Assert.Same(device, context.Graphics);
        Assert.Equal(swapchain, context.Swapchain);
        Assert.Same(fixture.World, context.World);
        Assert.Same(fixture.Files, context.Files);
        Assert.Same(fixture.FrameClock, context.FrameClock);
        Assert.Same(fixture.LogTail, context.LogTail);
        Assert.Same(context.Modules, context.Modules);
        Assert.Empty(context.Modules.Statuses);
    }

    [Fact]
    public void Constructor_NoSurface_WindowGraphicsAndSwapchainAbsent()
    {
        using ContextFixture fixture = new();

        Assert.Null(fixture.Context.Window);
        Assert.Null(fixture.Context.Graphics);
        Assert.Equal(default, fixture.Context.Swapchain);
    }

    [Fact]
    public void Constructor_StartsInStartingWithNothingDegradedOrRequested()
    {
        using ContextFixture fixture = new();
        EngineContext context = fixture.Context;

        Assert.Equal(HostPhase.Starting, context.Phase);
        Assert.Empty(context.Degradations);
        Assert.False(context.ExitRequested);
        Assert.False(context.ConsumeFrameNonSteady());
    }

    public static TheoryData<string> RequiredServices =>
        ["options", "logger", "platform", "world", "files", "frameClock", "logTail"];

    [Theory]
    [MemberData(nameof(RequiredServices))]
    public void Constructor_NullService_Throws(string parameter)
    {
        using ContextFixture fixture = new();

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => new EngineContext(
            parameter == "options" ? null! : fixture.Options,
            parameter == "logger" ? null! : fixture.Logger,
            parameter == "platform" ? null! : fixture.Platform,
            null,
            null,
            default,
            parameter == "world" ? null! : fixture.World,
            parameter == "files" ? null! : fixture.Files,
            parameter == "frameClock" ? null! : fixture.FrameClock,
            parameter == "logTail" ? null! : fixture.LogTail));

        Assert.Equal(parameter, exception.ParamName);
    }

    public static TheoryData<string> CheckedMembers =>
    [
        "Options", "Logger", "Platform", "Window", "Graphics", "Swapchain", "World", "Files", "Modules", "FrameClock",
        "LogTail", "Phase", "Degradations", "MarkFrameNonSteady", "ExitRequested", "ConsumeFrameNonSteady", "SetPhase",
        "AddDegradation",
    ];

    [Theory]
    [MemberData(nameof(CheckedMembers))]
    public void OtherThread_Throws(string member)
    {
        using ContextFixture fixture = new();
        EngineContext context = fixture.Context;
        HostFailure failure = new(HostStep.UserData, new EngineError(ErrorKind.Io, "no user data"));
        bool consume = member == "ConsumeFrameNonSteady";
        if (consume)
        {
            context.MarkFrameNonSteady(); // so a clear before the thread check shows below
        }

        Action call = member switch
        {
            "Options" => () => _ = context.Options,
            "Logger" => () => _ = context.Logger,
            "Platform" => () => _ = context.Platform,
            "Window" => () => _ = context.Window,
            "Graphics" => () => _ = context.Graphics,
            "Swapchain" => () => _ = context.Swapchain,
            "World" => () => _ = context.World,
            "Files" => () => _ = context.Files,
            "Modules" => () => _ = context.Modules,
            "FrameClock" => () => _ = context.FrameClock,
            "LogTail" => () => _ = context.LogTail,
            "Phase" => () => _ = context.Phase,
            "Degradations" => () => _ = context.Degradations,
            "MarkFrameNonSteady" => context.MarkFrameNonSteady,
            "ExitRequested" => () => _ = context.ExitRequested,
            "ConsumeFrameNonSteady" => () => context.ConsumeFrameNonSteady(),
            "SetPhase" => () => context.SetPhase(HostPhase.Running),
            _ => () => context.AddDegradation(failure),
        };

        Exception? exception = ModuleFixture.RunOnOtherThread(call);

        WrongThreadException wrongThread = Assert.IsType<WrongThreadException>(exception);
        Assert.Equal("EngineContext." + member, wrongThread.ApiName);

        // Nothing changed.
        Assert.Equal(consume, context.ConsumeFrameNonSteady());
        Assert.Equal(HostPhase.Starting, context.Phase);
        Assert.Empty(context.Degradations);
    }

    // Every public and internal member but RequestExit has an OtherThread_Throws row, so a new member needs one too.
    [Fact]
    public void CheckedMembers_ListEveryMemberButRequestExit()
    {
        const BindingFlags Declared =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        IEnumerable<string> properties = typeof(EngineContext).GetProperties(Declared)
            .Where(property => property.GetMethod is { IsPublic: true } or { IsAssembly: true })
            .Select(property => property.Name);
        IEnumerable<string> methods = typeof(EngineContext).GetMethods(Declared)
            .Where(method => !method.IsSpecialName && (method.IsPublic || method.IsAssembly))
            .Select(method => method.Name);

        string[] members =
            [.. properties.Concat(methods).Where(name => name != nameof(EngineContext.RequestExit)).Order(StringComparer.Ordinal)];

        Assert.Equal([.. CheckedMembers.Select(row => row.Data).Order(StringComparer.Ordinal)], members);
    }

    [Fact]
    public void RequestExit_AnyThread()
    {
        using ContextFixture fixture = new();
        EngineContext context = fixture.Context;
        Assert.False(context.ExitRequested);

        Assert.Null(ModuleFixture.RunOnOtherThread(context.RequestExit));

        Assert.True(context.ExitRequested);
        context.RequestExit();
        Assert.True(context.ExitRequested);
    }

    [Fact]
    public void MarkFrameNonSteady_SetAndCleared()
    {
        using ContextFixture fixture = new();
        EngineContext context = fixture.Context;

        context.MarkFrameNonSteady();
        context.MarkFrameNonSteady();

        Assert.True(context.ConsumeFrameNonSteady());
        Assert.False(context.ConsumeFrameNonSteady());
        context.MarkFrameNonSteady();
        Assert.True(context.ConsumeFrameNonSteady());
        Assert.False(context.ConsumeFrameNonSteady());
    }

    // The remarks' allocation sentence: every getter, RequestExit and MarkFrameNonSteady, plus the host's per-frame reads
    // of the two flags, over 1,000 calls each after a warm-up of the same calls.
    [Fact]
    public void Members_AllocateNothing()
    {
        using ContextFixture fixture = new();
        EngineContext context = fixture.Context;
        long checksum = ReadEveryMember(context);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            checksum += ReadEveryMember(context);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1001 * 13, checksum);
    }

    [Fact]
    public void SetPhase_LastPhaseWins()
    {
        using ContextFixture fixture = new();
        EngineContext context = fixture.Context;

        context.SetPhase(HostPhase.Running);
        Assert.Equal(HostPhase.Running, context.Phase);
        context.SetPhase(HostPhase.Splash);
        Assert.Equal(HostPhase.Splash, context.Phase);
    }

    // Each read adds 1 when it returns what the fixture gave the context (13 in all), so a skipped read changes the sum.
    private static long ReadEveryMember(EngineContext context)
    {
        long sum = 0;
        sum += context.Options is not null ? 1 : 0;
        sum += context.Logger is not null ? 1 : 0;
        sum += context.Platform is not null ? 1 : 0;
        sum += context.Window is null && context.Graphics is null && context.Swapchain == default ? 1 : 0;
        sum += context.World is not null ? 1 : 0;
        sum += context.Files is not null ? 1 : 0;
        sum += context.Modules is not null ? 1 : 0;
        sum += context.FrameClock is not null ? 1 : 0;
        sum += context.LogTail is not null ? 1 : 0;
        sum += context.Phase == HostPhase.Starting && context.Degradations.Count == 0 ? 1 : 0;
        context.RequestExit();
        sum += context.ExitRequested ? 1 : 0;
        context.MarkFrameNonSteady();
        sum += context.ConsumeFrameNonSteady() ? 1 : 0;
        sum += context.ConsumeFrameNonSteady() ? 0 : 1;
        return sum;
    }

    [Fact]
    public void AddDegradation_ListedInOrderThroughTheSameView()
    {
        using ContextFixture fixture = new();
        EngineContext context = fixture.Context;
        IReadOnlyList<HostFailure> view = context.Degradations;
        HostFailure first = new(HostStep.UserData, new EngineError(ErrorKind.Io, "no user data"));
        HostFailure second = new(HostStep.Modules, new EngineError(ErrorKind.Unavailable, "no audio"));

        context.AddDegradation(first);
        context.AddDegradation(second);

        Assert.Equal([first, second], context.Degradations);
        Assert.Equal([first, second], view);
        Assert.False(view is ICollection<HostFailure> { IsReadOnly: false });
    }
}
