using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed partial class InputServiceTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);

    // Two contexts and two actions of each kind, in the order the service gives out slots.
    private static readonly (string Name, ActionKind Kind)[] _onFoot =
        [("move", ActionKind.Axis2D), ("jump", ActionKind.Button), ("look", ActionKind.Axis2D)];

    private static readonly (string Name, ActionKind Kind)[] _driving =
        [("throttle", ActionKind.Axis1D), ("horn", ActionKind.Button), ("steer", ActionKind.Axis1D)];

    // A row per public member of the service and its view, read by reflection and named with its parameter types, so an
    // overload is a member of its own: a member without a case in Call fails its rows. A second row has invalid arguments,
    // where there are any.
    public static TheoryData<string, string, bool> Members()
    {
        TheoryData<string, string, bool> rows = [];
        const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        foreach (MethodInfo method in typeof(InputService).GetMethods(Declared).Concat(typeof(InputView).GetMethods(Declared)))
        {
            string type = method.DeclaringType!.Name;
            string member = $"{method.Name}({string.Join(',', method.GetParameters().Select(p => p.ParameterType.Name))})";
            rows.Add(type, member, true);
            if (method.GetParameters().Length > 0 && member != "IsKeyDown(Scancode)")
            {
                rows.Add(type, member, false);
            }
        }

        return rows;
    }

    [Fact]
    public void Constructor_NullOptionsOrMap_Throws()
    {
        ArgumentNullException noOptions = Assert.Throws<ArgumentNullException>(() => new InputService(null!));
        ArgumentNullException noMap = Assert.Throws<ArgumentNullException>(() => new InputService(new() { Map = null! }));

        Assert.Equal("options", noOptions.ParamName);
        Assert.Equal("options", noMap.ParamName);
        Assert.Contains("InputOptions.Map must not be null", noMap.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_LoggerWithoutRoomOrDisposed_Throws()
    {
        Logger logger = new(new() { Sinks = [] });
        InputOptions options = new() { Map = Map("player", _onFoot), Logger = logger };
        for (int i = 0; i < 1024; i++)
        {
            _ = logger.CreateCategory($"c{i}");
        }

        _ = Assert.Throws<InvalidOperationException>(() => new InputService(options));
        logger.Dispose();
        _ = Assert.Throws<ObjectDisposedException>(() => new InputService(options));
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1_048_576, true)]
    [InlineData(1023, false)]
    [InlineData(1_048_577, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void Options_TextCapacity_Range(int bytes, bool isValid)
    {
        InputOptions options = new() { Map = Map("player", _onFoot) };
        Assert.Equal(8192, options.TextCapacityBytes);

        Exception? failure = Record.Exception(() => new InputService(options with { TextCapacityBytes = bytes }));

        var e = failure as ArgumentOutOfRangeException;
        Assert.Equal(isValid, failure is null);
        Assert.Equal(isValid, e is null);
        Assert.Equal(isValid ? null : "options", e?.ParamName);
        Assert.Contains(isValid ? "" : "InputOptions.TextCapacityBytes must be from 1,024 to 1,048,576", e?.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void Lookups_ReturnTypedIds_NamesRoundTrip()
    {
        InputMap map = Map("player", _onFoot, _driving);
        InputService service = new(new() { Map = map });

        List<ActionId> ids = [];
        foreach ((string name, ActionKind kind) in _onFoot.Concat(_driving))
        {
            ActionId id = Get(service, kind, name);
            ids.Add(id);
            Assert.Equal(kind, id.Kind);
            Assert.False(id.IsDefault);
            Assert.Equal(name, service.GetName(id));
            Assert.True(service.TryGetAction(name, out ActionId untyped));
            Assert.Equal(id, untyped);
            Assert.Equal(id, Get(service, kind, name));
        }

        Assert.Equal([0, 1, 2, 3, 4, 5], ids.Select(id => (int)id.Slot));
        Assert.Same(map, service.Map);
    }

    [Theory]
    [InlineData(ActionKind.Button, "crouch", "Input map 'player' has no action 'crouch'.")]
    [InlineData(ActionKind.Axis1D, "crouch", "Input map 'player' has no action 'crouch'.")]
    [InlineData(ActionKind.Axis2D, "", "Input map 'player' has no action ''.")]
    [InlineData(ActionKind.Button, "Jump", "Input map 'player' has no action 'Jump'.")]
    [InlineData(ActionKind.Axis1D, "THROTTLE", "Input map 'player' has no action 'THROTTLE'.")]
    [InlineData(ActionKind.Axis2D, "movE", "Input map 'player' has no action 'movE'.")]
    [InlineData(ActionKind.Button, "throttle", "'throttle' is of kind Axis1D, not Button: look it up with InputService.GetAxis1D.")]
    [InlineData(ActionKind.Button, "move", "'move' is of kind Axis2D, not Button: look it up with InputService.GetAxis2D.")]
    [InlineData(ActionKind.Axis1D, "jump", "'jump' is of kind Button, not Axis1D: look it up with InputService.GetButton.")]
    [InlineData(ActionKind.Axis1D, "look", "'look' is of kind Axis2D, not Axis1D: look it up with InputService.GetAxis2D.")]
    [InlineData(ActionKind.Axis2D, "horn", "'horn' is of kind Button, not Axis2D: look it up with InputService.GetButton.")]
    [InlineData(ActionKind.Axis2D, "steer", "'steer' is of kind Axis1D, not Axis2D: look it up with InputService.GetAxis1D.")]
    [InlineData(ActionKind.Button, null, null)]
    [InlineData(ActionKind.Axis1D, null, null)]
    [InlineData(ActionKind.Axis2D, null, null)]
    public void Lookups_UnknownOrOtherKind_Throw(ActionKind kind, string? name, string? message)
    {
        InputService service = Player();

        ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => Get(service, kind, name!));

        Assert.Equal("name", e.ParamName);
        Assert.Equal(name is null ? typeof(ArgumentNullException) : typeof(ArgumentException), e.GetType());
        Assert.Contains(message ?? "null", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Lookup_LongName_MessageIsCutAndEscaped()
    {
        string name = "a\n" + new string('b', 298);

        ArgumentException e = Assert.Throws<ArgumentException>(() => Player().GetButton(name));

        Assert.Contains($"has no action 'a\\u000A{new string('b', 254)}...'.", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TryGetAction_Unknown_ReturnsFalse()
    {
        InputService service = Player();

        foreach (string name in (string[])["crouch", "Jump", ""])
        {
            Assert.False(service.TryGetAction(name, out ActionId action));
            Assert.Equal(default, action);
        }

        Assert.Equal("name", Assert.Throws<ArgumentNullException>(() => service.TryGetAction(null!, out _)).ParamName);
    }

    [Fact]
    public void GetName_DefaultOrForeignId_Throws()
    {
        InputMap map = Map("player", _onFoot, _driving);
        InputService service = new(new() { Map = map });
        InputService other = new(new() { Map = map });
        ActionId own = service.GetButton("jump").Id;
        ActionId foreign = other.GetButton("jump").Id;

        ArgumentException noAction = Assert.Throws<ArgumentException>(() => service.GetName(default(ActionId)));
        ArgumentException notOurs = Assert.Throws<ArgumentException>(() => service.GetName(foreign));
        ArgumentException notTheirs = Assert.Throws<ArgumentException>(() => other.GetName(own));

        Assert.All([noAction, notOurs, notTheirs], e => Assert.Equal("action", e.ParamName));
        Assert.Contains("default(ActionId), which identifies no action", noAction.Message, StringComparison.Ordinal);
        Assert.Contains("given out by another input service", notOurs.Message, StringComparison.Ordinal);
        Assert.Contains("given out by another input service", notTheirs.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Token_IsUniqueAndSkipsZero()
    {
        // A counter of the test's own, at its wrap past 0 and at int's.
        int counter = -2;
        Assert.Equal(uint.MaxValue, InputService.NextToken(ref counter));
        Assert.Equal(1u, InputService.NextToken(ref counter));
        counter = int.MaxValue;
        Assert.Equal(0x8000_0000u, InputService.NextToken(ref counter));

        InputMap map = Map("player", _onFoot);
        uint[] services = OnFourThreads(250, () => new InputService(new() { Map = map }).GetButton("jump").Id.Token);
        Assert.DoesNotContain(0u, services);
        Assert.Equal(1000, services.Distinct().Count());

        // The threads race for the counter alone here, and pass 0 while they do.
        counter = -50_000;
        uint[] tokens = OnFourThreads(25_000, () => InputService.NextToken(ref counter));
        Assert.DoesNotContain(0u, tokens);
        Assert.Equal(100_000, tokens.Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_OtherThread_Throw(string type, string member, bool valid)
    {
        InputService service = Player();
        InputView view = service.Frame;
        InputMap map = service.Map;
        ActionId[] ids = [service.GetButton("jump").Id, service.GetAxis1D("steer").Id, service.GetAxis2D("move").Id];
        InputContextId[] contexts = [service.GetContext("context0"), service.GetContext("context1")];
        Exception? failure = null;

        Thread thread = new(() => failure = Record.Exception(() => Call(service, view, member, valid, map, ids, contexts)));
        thread.Start();

        Assert.True(thread.Join(_timeout));
        WrongThreadException e = Assert.IsType<WrongThreadException>(failure);
        string name = member[..member.IndexOf('(', StringComparison.Ordinal)];
        Assert.Equal($"{type}.{name.Replace("get_", "", StringComparison.Ordinal)}", e.ApiName);
        Assert.Equal(Environment.CurrentManagedThreadId, e.ExpectedThreadId);

        // On the service's own thread the call succeeds, or its arguments are refused.
        Exception? own = Record.Exception(() => Call(service, view, member, valid, map, ids, contexts));
        Assert.True(valid ? own is null : own is ArgumentException);
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        InputService service = Player();
        _ = Exercise(service, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(service, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // Per round: the slots 1, 3 and 0, "steer" (slot 5, 5 characters) and the 6 actions of the map.
        Assert.Equal(1000 * (1 + 3 + 0 + 5 + 5 + 6), checksum);
    }

    private static long Exercise(InputService service, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            checksum += service.GetButton("jump").Id.Slot;
            checksum += service.GetAxis1D("throttle").Id.Slot;
            checksum += service.GetAxis2D("move").Id.Slot;
            checksum += service.TryGetAction("steer", out ActionId steer) ? steer.Slot : 0;
            checksum += service.TryGetAction("crouch", out _) ? 1 : 0;
            checksum += service.GetName(steer).Length;
            checksum += service.Map.ActionCount;
        }

        return checksum;
    }

    // The ids are a button's, a 1D axis's and a 2D axis's, the contexts the one in the stack and one that isn't.
    private static void Call(
        InputService service, InputView view, string member, bool valid, InputMap map, ActionId[] ids, InputContextId[] contexts)
    {
        ButtonAction button = valid ? new(ids[0]) : default;
        InputContextId top = valid ? contexts[0] : default;
        _ = member switch
        {
            "get_Map()" => service.Map,
            "get_FrameCount()" => service.FrameCount,
            "get_Mouse()" => service.Mouse,
            "get_Frame()" => service.Frame,
            "get_Fixed()" => service.Fixed,
            "get_FixedStepCount()" => service.FixedStepCount,
            "SetMap(InputMap)" => SetMap(service, valid ? map : null!),
            "BeginFrame(PlatformEventBatch,TimeSpan)" => BeginFrame(service, valid ? TimeSpan.Zero : TimeSpan.MinValue),
            "BeginFixedStep()" => BeginFixedStep(service),
            "MarkBatchesSkipped()" => MarkBatchesSkipped(service),
            "Rebase()" => Rebase(service),
            "IsKeyDown(Scancode)" => service.IsKeyDown(Scancode.A),
            "GetButton(String)" => service.GetButton(valid ? "jump" : null!),
            "GetAxis1D(String)" => service.GetAxis1D(valid ? "steer" : null!),
            "GetAxis2D(String)" => service.GetAxis2D(valid ? "move" : null!),
            "TryGetAction(String,ActionId&)" => service.TryGetAction(valid ? "jump" : null!, out _),
            "GetName(ActionId)" => (object)service.GetName(button.Id),
            "GetName(InputContextId)" => service.GetName(top),
            "GetContext(String)" => service.GetContext(valid ? "context1" : null!),
            "PushContext(InputContextId)" => PushContext(service, valid ? contexts[1] : default),
            "PopContext(InputContextId)" => PopContext(service, top),
            "IsContextActive(InputContextId)" => service.IsContextActive(top),
            "get_ContextDepth()" => service.ContextDepth,
            "get_WantsTextInput()" => service.WantsTextInput,
            "get_Text()" => service.Text.Length,
            "get_TruncatedTextCount()" => service.TruncatedTextCount,
            "StartRebind(RebindRequest)" => service.StartRebind(valid ? new() { Slot = new(ids[0], 0, CompositePart.None) } : null!),
            "SetBinding(BindingSlot,InputControl)" => SetBinding(service, new(button.Id, 0, CompositePart.None)),
            "ResetBinding(BindingSlot)" => Run(() => service.ResetBinding(new(button.Id, 0, CompositePart.None))),
            "ResetBindings()" => Run(service.ResetBindings),
            "GetUserBindings()" => service.GetUserBindings(),
            "ApplyUserBindings(UserBindings)" => service.ApplyUserBindings(valid ? new("player", []) : null!),
            "StartRecording(InputRecorderOptions)" => service.StartRecording(valid ? new() : null!),
            "GetContextAt(Int32)" => service.GetContextAt(valid ? 0 : -1),
            "get_Kind()" => view.Kind,
            "IsPressed(ButtonAction)" => view.IsPressed(button),
            "WasPressed(ButtonAction)" => view.WasPressed(button),
            "WasReleased(ButtonAction)" => view.WasReleased(button),
            "GetPressCount(ButtonAction)" => view.GetPressCount(button),
            "GetMagnitude(ButtonAction)" => view.GetMagnitude(button),
            "GetValue(Axis1DAction)" => view.GetValue(valid ? new Axis1DAction(ids[1]) : default),
            "GetValue(Axis2DAction)" => view.GetValue(valid ? new Axis2DAction(ids[2]) : default),
            _ => throw new ArgumentOutOfRangeException(nameof(member), member, "Add a case for this member."),
        };
    }

    private static object? PushContext(InputService service, InputContextId context)
    {
        service.PushContext(context);
        return null;
    }

    private static object? Run(Action call)
    {
        call();
        return null;
    }

    private static object? SetBinding(InputService service, BindingSlot slot)
    {
        service.SetBinding(slot, InputControl.ForKey(Scancode.W));
        return null;
    }

    private static object? PopContext(InputService service, InputContextId context)
    {
        service.PopContext(context);
        return null;
    }

    // Four threads that start together call next perThread times each. Returns every result.
    private static uint[] OnFourThreads(int perThread, Func<uint> next)
    {
        const int Threads = 4;
        uint[] results = new uint[Threads * perThread];
        ConcurrentQueue<Exception> failures = [];
        using Barrier start = new(Threads);
        Thread[] threads = [.. Enumerable.Range(0, Threads).Select(t => new Thread(() =>
        {
            Exception? failure = Record.Exception(() =>
            {
                Assert.True(start.SignalAndWait(_timeout));
                for (int i = 0; i < perThread; i++)
                {
                    results[(t * perThread) + i] = next();
                }
            });
            if (failure is not null)
            {
                failures.Enqueue(failure);
            }
        }))];

        Array.ForEach(threads, thread => thread.Start());
        Assert.All(threads, thread => Assert.True(thread.Join(_timeout)));
        Assert.Empty(failures);
        return results;
    }

    private static InputService Player(WindowId window = default) =>
        new(new() { Map = Map("player", _onFoot, _driving), Window = window });

    private static ActionId Get(InputService service, ActionKind kind, string name) => kind switch
    {
        ActionKind.Button => service.GetButton(name).Id,
        ActionKind.Axis1D => service.GetAxis1D(name).Id,
        ActionKind.Axis2D => service.GetAxis2D(name).Id,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // A map with a context per list of actions.
    private static InputMap Map(string name, params (string Name, ActionKind Kind)[][] contexts) =>
        InputMap.Create(new()
        {
            Name = name,
            Contexts =
            [
                .. contexts.Select((actions, i) => new InputContextDefinition
                {
                    Name = $"context{i}",
                    Actions = [.. actions.Select(a => new InputActionDefinition { Name = a.Name, Kind = a.Kind })],
                }),
            ],
        }).Value;
}
