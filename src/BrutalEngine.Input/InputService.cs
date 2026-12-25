using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// The input service: it holds the game's input map and the stack of its contexts, gives out the typed ids of the map's
/// actions, keeps the state of the keyboard and the mouse, and works out from it which button actions are pressed and what
/// the axis actions read.
/// </summary>
/// <remarks>
/// <para>
/// A game looks its actions up by name once, at setup, and keeps the ids. Names are compared exactly, case included. An
/// id belongs to the service that gave it out: another service refuses it, even one with the same map (until 2^32 - 1
/// services have been created in the process, when the numbers that tell them apart start over).
/// </para>
/// <para>
/// The map's contexts (gameplay, a menu, a chat box) form a stack, and only the actions of the contexts in it count: every
/// other action reads idle. A context takes the controls it binds away from the ones below it. The stack starts as
/// <see cref="InputOptions.InitialContexts"/> says, and <see cref="PushContext"/> and <see cref="PopContext"/> change it.
/// </para>
/// <para>
/// Give every batch of events the platform pumps to <see cref="BeginFrame"/>, one per frame. Then read the actions through
/// <see cref="Frame"/>, and the raw state with <see cref="IsKeyDown"/> and <see cref="Mouse"/>. Presses, motion, wheel
/// amounts and text count from the input window (<see cref="InputOptions.Window"/>) while it has the focus. The service
/// assumes that it has the focus at first, and after <see cref="MarkBatchesSkipped"/>.
/// </para>
/// <para>
/// While a context for text is on top of the stack, a chat box for example, <see cref="Text"/> has what was typed in the
/// frame. <see cref="WantsTextInput"/> says when the window should ask the OS for it.
/// </para>
/// <para>
/// A settings menu calls <see cref="StartRebind"/> to learn which control the player presses next. Until the press every action
/// reads idle. <see cref="RebindOperation.Apply"/> then gives the control to the slot, and <see cref="SetBinding"/> gives it one
/// without a press. <see cref="ResetBinding"/> and <see cref="ResetBindings"/> bring the map's controls back.
/// <see cref="SetMap"/> keeps what the player changed, as far as it fits the new map. <see cref="UserBindingsFile"/> saves it
/// and loads it at the next start.
/// </para>
/// <para>
/// Code that runs in fixed steps reads the actions through <see cref="Fixed"/> instead. Call <see cref="BeginFixedStep"/>
/// before each step, after the frame's <see cref="BeginFrame"/>. A frame can have any number of steps, none included, and
/// each press, release and movement still reaches exactly one of them. Call <see cref="Rebase"/> where the game's input
/// starts, for example after a loading screen, so that nothing from before reaches an action.
/// </para>
/// <para>
/// No key or button stays down because its release was lost. Releases count from any window, focused or not, and
/// everything held is released when the input window loses the focus, gets it back or is restored. The price is that a key
/// still held at that moment has to be pressed again. If a pumped batch never reaches <see cref="BeginFrame"/>, call
/// <see cref="MarkBatchesSkipped"/>.
/// </para>
/// <para>
/// Ids never go stale. <see cref="SetMap"/> replaces the map, and every action name and context name of this map or an
/// earlier one keeps its id for the service's life. So an id stays valid while the current map lacks its action or context,
/// and a lookup still finds the name.
/// </para>
/// <para>
/// Threading: the thread that creates the service owns it. Every member throws <see cref="WrongThreadException"/>
/// naming it when called from another thread, in every build, before it checks its arguments.
/// </para>
/// <para>
/// The constructor, <see cref="SetMap"/>, <see cref="StartRebind"/>, <see cref="RebindOperation.Apply"/>,
/// <see cref="SetBinding"/>, <see cref="ResetBinding"/>, <see cref="ResetBindings"/>, <see cref="GetUserBindings"/>,
/// <see cref="ApplyUserBindings"/> and <see cref="StartRecording"/> allocate, so they don't belong in a frame of gameplay. No
/// other member allocates, except when it throws, and <see cref="BeginFrame"/> when a rebind completes with conflicts. The
/// service holds no native resource, so there is nothing to dispose.
/// </para>
/// </remarks>
public sealed partial class InputService
{
    // The last token's counter. A token is unique in the process until 2^32 of them have been given out.
    private static int _lastToken;

    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly ActionTable _actions = new();
    private readonly uint _token = NextToken(ref _lastToken);
    private readonly LogCategory _log;
    private readonly InputDevices _devices;
    private readonly InputView _frame;
    private readonly InputView _fixed;
    private InputMap _map;
    private ActionEvaluator _evaluator;
    private long _frameCount;
    private long _fixedStepCount;

    /// <summary>Creates a service with a map. The calling thread owns the service.</summary>
    /// <param name="options">The settings. Read here and not kept, except for the logger.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/> or its <see cref="InputOptions.Map"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="InputOptions.InitialContexts"/> has more than 16 names, or one that is <see langword="null"/>, isn't a
    /// context of the map or is there twice. The message names the first of them.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="InputOptions.TextCapacityBytes"/> is below 1,024 or above 1,048,576.
    /// </exception>
    /// <exception cref="ObjectDisposedException"><see cref="InputOptions.Logger"/> is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="InputOptions.Logger"/> has no <c>Input</c> category yet and no room for one more.
    /// </exception>
    public InputService(InputOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int[] initialContexts = options.Validate();
        _log = options.Logger?.CreateCategory("Input") ?? default;
        _map = options.Map;
        Bindings = _map.Definition;
        _actions.Add(_map);
        _mapContexts = _contexts.Add(_map);
        _stack.AddRange(initialContexts.Select(place => _mapContexts[place]));
        _devices = new InputDevices(options.Window);
        _text = new FrameText(options.TextCapacityBytes);
        _evaluator = CreateEvaluator();
        _frame = new InputView(this, InputViewKind.Frame);
        _fixed = new InputView(this, InputViewKind.FixedStep);
    }

    /// <summary>
    /// The current map: the one given to the constructor or to the last <see cref="SetMap"/> that succeeded. What
    /// <see cref="SetBinding"/>, <see cref="RebindOperation.Apply"/> and <see cref="ApplyUserBindings"/> change isn't in it.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public InputMap Map
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.Map");
            return _map;
        }
    }

    /// <summary>The number of <see cref="BeginFrame"/> calls so far, without those that threw.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public long FrameCount
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.FrameCount");
            return _frameCount;
        }
    }

    /// <summary>The number of <see cref="BeginFixedStep"/> calls so far.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public long FixedStepCount
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.FixedStepCount");
            return _fixedStepCount;
        }
    }

    /// <summary>
    /// The mouse after the last <see cref="BeginFrame"/>. Raw state, whatever the map binds: for tools and overlays.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public MouseSnapshot Mouse
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.Mouse");
            return _devices.Mouse;
        }
    }

    /// <summary>The actions in this frame: the same view for the service's life.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public InputView Frame
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.Frame");
            return _frame;
        }
    }

    /// <summary>
    /// The actions in the current fixed step: the same view for the service's life. Until the first
    /// <see cref="BeginFixedStep"/> it reads an interval without events.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public InputView Fixed
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.Fixed");
            return _fixed;
        }
    }

    /// <summary>
    /// Starts a frame: applies one pump's events, in their order, to the state of the keyboard and the mouse and to the
    /// button actions in <see cref="Frame"/>, then works out its axis actions. Takes the pump's text into <see cref="Text"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The press and release edges of the frame before are forgotten first, so <see cref="Frame"/> has those of this batch.
    /// <see cref="Fixed"/> doesn't change: what the batch brings waits for the next <see cref="BeginFixedStep"/>.
    /// </para>
    /// <para>
    /// A key press counts once: a press of a key that is already down changes nothing, and an OS key repeat only adds a press
    /// to the actions with <see cref="InputActionDefinition.KeyRepeat"/>. Mouse buttons count once too. The other rules are
    /// under <see cref="IsKeyDown"/>, <see cref="Mouse"/> and <see cref="InputOptions.Window"/>. A motion or wheel event with
    /// a NaN or an infinite value is ignored, and so is every kind of event the service doesn't use.
    /// </para>
    /// <para>
    /// When the input window loses the focus, gets it back or is restored, everything held is released at that place in
    /// the order. While it doesn't have the focus, presses, motion, wheel amounts and text are ignored.
    /// </para>
    /// <para>
    /// Allocates nothing, whatever the size of the batch. Only a press that completes an operation of <see cref="StartRebind"/>
    /// does, when it has <see cref="RebindOperation.Conflicts"/> to list.
    /// </para>
    /// </remarks>
    /// <param name="events">
    /// The events of one pump. Read here and not kept, so the platform can pump again after this returns.
    /// </param>
    /// <param name="frameDelta">The time since the last frame, zero or more. Checked, and so far only a recording keeps it.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="frameDelta"/> is negative. No event was applied, <see cref="Frame"/> and <see cref="Text"/> read as
    /// before, the frame doesn't count, and a skip noted by <see cref="MarkBatchesSkipped"/> still stands.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// An event's text isn't in <paramref name="events"/>, which can't happen with a batch of a
    /// <see cref="PlatformEventBuffer"/>. During a recording (<see cref="StartRecording"/>) nothing has changed then. Without
    /// one, the events before it have been applied.
    /// </exception>
    public void BeginFrame(PlatformEventBatch events, TimeSpan frameDelta)
    {
        _owner.ThrowIfNotCurrentThread("InputService.BeginFrame");
        ArgumentOutOfRangeException.ThrowIfLessThan(frameDelta, TimeSpan.Zero);
        if (_recorder?.TryAddFrame(events, frameDelta, _devices.Window, _devices.IsSkipPending) == false)
        {
            _recorder = null;
        }

        _evaluator.BeginFrame();
        _text.Clear();
        ActionListener listener = new(this, IsTextOnTop ? _text : null);
        _devices.Apply(events, ref listener);
        if (IsListening)
        {
            _devices.ClearAmounts();
        }

        _evaluator.EndFrame(_devices.Motion, _devices.Wheel, _devices.Mouse.Position);
        _frameCount++;
    }

    /// <summary>
    /// Starts a fixed step: moves everything that has happened since the step before, or since a later
    /// <see cref="Rebase"/>, into <see cref="Fixed"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The first step after a batch gets every press and release, all the motion and all the wheel amounts that no step has
    /// had yet, those of frames without a step included. More steps in the same frame get none of them, so nothing is lost and
    /// nothing counts twice. What is held, and where the mouse is, reads the same in all of them: as the last batch left it.
    /// What moves while an operation of <see cref="StartRebind"/> listens is left out.
    /// </para>
    /// <para>
    /// So the first step after a long time without one, such as a menu or a loading screen, gets everything of that time at
    /// once, which can turn a camera around. Call <see cref="Rebase"/> before that step to leave it out.
    /// </para>
    /// <para>
    /// Before the first <see cref="BeginFrame"/> a step has nothing to report, and counts. Allocates nothing.
    /// </para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public void BeginFixedStep()
    {
        _owner.ThrowIfNotCurrentThread("InputService.BeginFixedStep");
        _evaluator.BeginFixedStep();
        _fixedStepCount++;
        if (_recorder?.TryAddFixedStep() == false)
        {
            _recorder = null;
        }
    }

    /// <summary>
    /// Makes this moment the start of the game's input, for example after a loading screen: nothing from before it reaches an
    /// action.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call it after the frame's <see cref="BeginFrame"/>. Presses and motion that were queued while a load blocked the thread
    /// only arrive with the next batch, and count when that comes after this call.
    /// </para>
    /// <para>
    /// A key or mouse button that is down now drives no action until it has been released and pressed again. Neither this
    /// call nor that release makes an edge, and its key repeats add no presses. <see cref="IsKeyDown"/> and
    /// <see cref="Mouse"/> still show it as held.
    /// </para>
    /// <para>
    /// <see cref="Frame"/> and <see cref="Fixed"/> change at once, to an interval without events: no edges, no motion and no
    /// wheel amounts, and <see cref="Text"/> is empty. What no fixed step has had yet is forgotten, and so is a part of a wheel
    /// notch. The mouse's position is
    /// kept, and an axis bound to it reads it. The context stack is the current one: after a <see cref="PopContext"/>, the
    /// context's actions read idle at once and make no release edge.
    /// </para>
    /// <para>
    /// <see cref="FrameCount"/> and <see cref="FixedStepCount"/> don't change, and a skip noted by
    /// <see cref="MarkBatchesSkipped"/> still stands. Allocates nothing.
    /// </para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public void Rebase()
    {
        _owner.ThrowIfNotCurrentThread("InputService.Rebase");
        _evaluator.Rebase(_devices.Mouse.Position);
        _text.Clear();
    }

    /// <summary>
    /// Says that a batch the platform pumped never reached <see cref="BeginFrame"/>. The releases in it are lost, so the
    /// next <see cref="BeginFrame"/> releases everything held before it applies its first event.
    /// </summary>
    /// <remarks>
    /// <para>
    /// That <see cref="BeginFrame"/> also takes the input window to have the focus, until an event says that it lost it:
    /// the lost batch may have held the event that gave the focus back, and without it all input would be ignored. If the
    /// window doesn't have the focus, the OS sends its keys elsewhere, and only the mouse over the window counts until the
    /// next focus event.
    /// </para>
    /// <para>
    /// Several calls before one <see cref="BeginFrame"/> count as one, and the state doesn't change until then. The
    /// pointer stays as it was: where it moved, entered or left in the lost batch is unknown until the next event about
    /// it. Allocates nothing.
    /// </para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public void MarkBatchesSkipped()
    {
        _owner.ThrowIfNotCurrentThread("InputService.MarkBatchesSkipped");
        _devices.MarkSkipped();
    }

    /// <summary>
    /// Whether a key is held after the last <see cref="BeginFrame"/>. Raw state, whatever the map binds: for tools and
    /// overlays.
    /// </summary>
    /// <param name="scancode">
    /// The key. Any value: <see cref="Scancode.Unknown"/> and values from 512, which no key has, are never held.
    /// </param>
    /// <returns><see langword="true"/> while the key is down.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public bool IsKeyDown(Scancode scancode)
    {
        _owner.ThrowIfNotCurrentThread("InputService.IsKeyDown");
        return _devices.IsKeyDown(scancode);
    }

    /// <summary>Replaces the map, for example after its file was edited while the game runs. Every id stays valid.</summary>
    /// <remarks>
    /// <para>
    /// An action name the service has had keeps its id, and a new one gets the next id. Context names do the same. The whole
    /// map is checked before anything changes, so after one of the exceptions below the service has the map, the player's
    /// changes, the names, the ids and the context stack it had, and its actions read as before. Allocates.
    /// </para>
    /// <para>
    /// The context stack keeps its order and loses the contexts that the new map lacks. A stack that loses all it had becomes
    /// the new map's first context, and an empty one stays empty.
    /// </para>
    /// <para>
    /// The actions then start over as with <see cref="Rebase"/>, even when the map is the current one. So a new map never
    /// triggers an action by itself: a key or mouse button that is down drives no action until it has been released and
    /// pressed again, what no fixed step has had yet is forgotten, and <see cref="Text"/> is empty.
    /// </para>
    /// <para>
    /// What <see cref="SetBinding"/>, <see cref="RebindOperation.Apply"/> and <see cref="ApplyUserBindings"/> have changed stays.
    /// A change belongs to the action's name, the index of the binding and the part, so it replaces whatever control the new
    /// map has there, and stays a change when that is the same one. Past the new map's bindings it is an added binding, after
    /// ones without a control where some are missing in between.
    /// </para>
    /// <para>
    /// A change that doesn't fit is dropped, and doesn't come back with a later map: the new map lacks the action or the part,
    /// the action can't get a binding there, or the slot can't take the control. One <see cref="LogLevel.Information"/> line
    /// names the first 8 of them and says how many more there are. They are in the order of the changes, and a slot that is
    /// changed again keeps its place until it is reset. The line is written last, so if <see cref="InputOptions.Logger"/>
    /// throws, the new map is in use all the same.
    /// </para>
    /// <para>
    /// The entries of <see cref="ApplyUserBindings"/> that the old map couldn't take stay in <see cref="GetUserBindings"/> when
    /// the new map has the same name, and aren't tried on it. When it has another name, they are gone.
    /// </para>
    /// <para>
    /// The last operation of <see cref="StartRebind"/> is cancelled, whether it listens or has completed. One that is applied
    /// stays so.
    /// </para>
    /// <para>
    /// A map with other content ends a recording (<see cref="StartRecording"/>), because a recording belongs to one map, and
    /// <see cref="InputRecorder.IsTruncated"/> is <see langword="true"/> then. It ends a replay too
    /// (<see cref="InputReplayer"/>). With a map of the same content both go on.
    /// </para>
    /// </remarks>
    /// <param name="map">The new map. Kept, not copied: a map is immutable, and services can share one.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The map has an action name with another kind than an earlier map of the service gave it, which the typed ids
    /// already given out can't take, or it would take the service past 65,536 different action names, or context names, over
    /// its life. The message names the action, or says that it is the contexts.
    /// </exception>
    public void SetMap(InputMap map)
    {
        _owner.ThrowIfNotCurrentThread("InputService.SetMap");
        ArgumentNullException.ThrowIfNull(map);
        _contexts.ThrowIfRefused(map);
        (BindingOverride[] kept, BindingOverride[] dropped) = BindingOverrides.Split(map.Definition, _overrides);
        InputMapDefinition bindings = BindingOverrides.PutOn(map.Definition, kept);
        _actions.Add(map);
        _rebind?.Cancel();
        bool isSameContent = map.ContentHash.SequenceEqual(_map.ContentHash);
        _mapContexts = _contexts.Add(map);
        _keptEntries = map.Name == _map.Name ? _keptEntries : [];
        _map = map;
        KeepContextsOfMap();
        _overrides = kept;
        Bindings = bindings;
        _evaluator = CreateEvaluator();
        _text.Clear();
        if (!isSameContent)
        {
            _recorder?.Truncate();
            _recorder = null;
            _replayer = null;
        }

        // Last, because a sink can throw.
        if (dropped.Length > 0)
        {
            LogDropped(dropped);
        }
    }

    /// <summary>Looks up a button action by name.</summary>
    /// <param name="name">The action's name, in the current map or an earlier one.</param>
    /// <returns>The action's id: the same one on every call.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// No map of the service has the name, or its action is of another kind. The message says which, and names the lookup
    /// for that kind.
    /// </exception>
    public ButtonAction GetButton(string name) => new(Find(name, ActionKind.Button, "InputService.GetButton"));

    /// <summary>Looks up a 1D axis action by name.</summary>
    /// <param name="name">The action's name, in the current map or an earlier one.</param>
    /// <returns>The action's id: the same one on every call.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// No map of the service has the name, or its action is of another kind. The message says which, and names the lookup
    /// for that kind.
    /// </exception>
    public Axis1DAction GetAxis1D(string name) => new(Find(name, ActionKind.Axis1D, "InputService.GetAxis1D"));

    /// <summary>Looks up a 2D axis action by name.</summary>
    /// <param name="name">The action's name, in the current map or an earlier one.</param>
    /// <returns>The action's id: the same one on every call.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// No map of the service has the name, or its action is of another kind. The message says which, and names the lookup
    /// for that kind.
    /// </exception>
    public Axis2DAction GetAxis2D(string name) => new(Find(name, ActionKind.Axis2D, "InputService.GetAxis2D"));

    /// <summary>Looks up an action of any kind by name, without throwing when there is none.</summary>
    /// <param name="name">The action's name, in the current map or an earlier one.</param>
    /// <param name="action">
    /// The action's untyped id, the one its typed id wraps, or <c>default(ActionId)</c> when this returns
    /// <see langword="false"/>.
    /// </param>
    /// <returns><see langword="true"/> when a map of the service has the name.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public bool TryGetAction(string name, out ActionId action)
    {
        _owner.ThrowIfNotCurrentThread("InputService.TryGetAction");
        ArgumentNullException.ThrowIfNull(name);
        bool found = _actions.TryFind(name, out ushort slot, out ActionKind kind);
        action = found ? new ActionId(slot, _token, kind) : default;
        return found;
    }

    /// <summary>The name of an action, from its id.</summary>
    /// <param name="action">An id this service gave out.</param>
    /// <returns>The name the action has in the service's maps.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="action"/> is <c>default(ActionId)</c>, or another service gave it out. The message says which.
    /// </exception>
    public string GetName(ActionId action)
    {
        _owner.ThrowIfNotCurrentThread("InputService.GetName");
        return _actions.NameOf(SlotOf(action, nameof(action)));
    }

    /// <summary>Advances a counter and returns its value as a token, passing over 0, the token of a default id.</summary>
    /// <param name="counter">The counter. Any number of threads can advance it at once.</param>
    /// <returns>A token no other call on the counter gets until it has gone through all 2^32 - 1 of them.</returns>
    internal static uint NextToken(ref int counter)
    {
        uint token;
        do
        {
            token = unchecked((uint)Interlocked.Increment(ref counter));
        }
        while (token == 0);

        return token;
    }

    /// <summary>
    /// The slot of an id this service gave out: the one check of ids that callers pass in. It doesn't check the thread.
    /// </summary>
    /// <param name="action">The id.</param>
    /// <param name="paramName">The caller's parameter name, reported by the exception.</param>
    /// <returns>The slot, one the action table has.</returns>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    internal int SlotOf(ActionId action, string paramName)
    {
        // The service's token is never 0, so this refuses a default id too.
        if (action.Token != _token)
        {
            throw new ArgumentException(
                action.IsDefault
                    ? "The action id is default(ActionId), which identifies no action."
                    : "The action id was given out by another input service; an id works only with the service it came from.",
                paramName);
        }

        return action.Slot;
    }

    /// <summary>Checks the thread for a member of <see cref="InputView"/> that reads nothing from the service.</summary>
    /// <param name="apiName">The member, reported when the calling thread isn't the owner.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    internal void ThrowIfNotOwnerThread(string apiName) => _owner.ThrowIfNotCurrentThread(apiName);

    /// <summary>The state of a button action in a view, which the members of <see cref="InputView"/> read.</summary>
    /// <param name="kind">The view's kind.</param>
    /// <param name="action">The id.</param>
    /// <param name="apiName">The member that reads it, reported when the calling thread isn't the owner.</param>
    /// <returns>The state, idle when the action's context isn't in the stack or the current map lacks the action.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    internal ButtonState StateOf(InputViewKind kind, ButtonAction action, string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        return _evaluator.StateOf(kind, SlotOf(action.Id, nameof(action)));
    }

    /// <summary>The value of an axis action in a view, which <see cref="InputView"/> reads.</summary>
    /// <param name="kind">The view's kind.</param>
    /// <param name="action">The id of an axis action.</param>
    /// <param name="apiName">The member that reads it, reported when the calling thread isn't the owner.</param>
    /// <returns>
    /// The value, a 1D axis's in X. Zero when the action's context isn't in the stack or the current map lacks the action.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    internal Vector2 ValueOf(InputViewKind kind, ActionId action, string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        return _evaluator.ValueOf(kind, SlotOf(action, nameof(action)));
    }

    private ActionId Find(string name, ActionKind kind, string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ArgumentNullException.ThrowIfNull(name);
        if (!_actions.TryFind(name, out ushort slot, out ActionKind actual))
        {
            throw new ArgumentException($"Input map '{_map.Name}' has no action '{InputMessageText.Quote(name)}'.", nameof(name));
        }

        if (actual != kind)
        {
            // Each lookup is named after its kind. The name is one a map has, so it's short and has nothing to escape.
            throw new ArgumentException(
                $"Action '{name}' is of kind {actual}, not {kind}: look it up with InputService.Get{actual}.", nameof(name));
        }

        return new ActionId(slot, _token, actual);
    }

    // The evaluator has each press before the rebind does. So when that press ends it, the press is among what is held.
    private readonly struct ActionListener(InputService service, FrameText? text) : IControlListener
    {
        public void KeyChanged(Scancode scancode, Keycode keycode, bool isDown)
        {
            service._evaluator.ChangeKey(scancode, keycode, isDown);
            if (isDown)
            {
                service._rebind?.PressKey(scancode, keycode);
            }
        }

        public void ButtonChanged(MouseButton button, bool isDown)
        {
            service._evaluator.ChangeButton(button, isDown);
            if (isDown)
            {
                service._rebind?.Press(InputControl.ForMouseButton(button));
            }
        }

        public void KeyRepeated(Scancode scancode, Keycode keycode) => service._evaluator.RepeatKey(scancode, keycode);

        public void WheelTurned(Vector2 amounts)
        {
            Vector2 notches = service._evaluator.TurnWheel(amounts);
            service._rebind?.TurnWheel(notches);
        }

        public void TextEntered(ReadOnlySpan<byte> utf8) => text?.Append(utf8);
    }
}
