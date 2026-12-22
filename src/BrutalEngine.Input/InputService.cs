using System;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// The input service: it holds the game's input map, gives out the typed ids of the map's actions, and keeps the state of
/// the keyboard and the mouse.
/// </summary>
/// <remarks>
/// <para>
/// A game looks its actions up by name once, at setup, and keeps the ids. Names are compared exactly, case included. An
/// id belongs to the service that gave it out: another service refuses it, even one with the same map (until 2^32 - 1
/// services have been created in the process, when the numbers that tell them apart start over).
/// </para>
/// <para>
/// Give every batch of events the platform pumps to <see cref="BeginFrame"/>, one per frame, and read the raw state it
/// leaves with <see cref="IsKeyDown"/> and <see cref="Mouse"/>. Nothing works out the state of the actions yet. Presses,
/// motion and wheel amounts count from the input window (<see cref="InputOptions.Window"/>) while it has the focus. The
/// service assumes that it has the focus at first, and after <see cref="MarkBatchesSkipped"/>.
/// </para>
/// <para>
/// No key or button stays down because its release was lost. Releases count from any window, focused or not, and
/// everything held is released when the input window loses the focus, gets it back or is restored. The price is that a key
/// still held at that moment has to be pressed again. If a pumped batch never reaches <see cref="BeginFrame"/>, call
/// <see cref="MarkBatchesSkipped"/>.
/// </para>
/// <para>
/// Ids never go stale. <see cref="SetMap"/> replaces the map, and every action name of this map or an earlier one keeps
/// its id for the service's life. So an id stays valid while the current map lacks its action, and a lookup still finds
/// that action's name.
/// </para>
/// <para>
/// Threading: the thread that creates the service owns it. Every member throws <see cref="WrongThreadException"/>
/// naming it when called from another thread, in every build, before it checks its arguments.
/// </para>
/// <para>
/// The constructor and <see cref="SetMap"/> allocate, so they don't belong in a frame. No other member allocates, except
/// when it throws. The service holds no native resource, so there is nothing to dispose.
/// </para>
/// </remarks>
public sealed class InputService
{
    // The last token's counter. A token is unique in the process until 2^32 of them have been given out.
    private static int _lastToken;

    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly ActionTable _actions = new();
    private readonly uint _token = NextToken(ref _lastToken);
    private readonly InputDevices _devices;
    private InputMap _map;
    private long _frameCount;

    /// <summary>Creates a service with a map. The calling thread owns the service.</summary>
    /// <param name="options">The settings. Read here and not kept.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/> or its <see cref="InputOptions.Map"/> is <see langword="null"/>.
    /// </exception>
    public InputService(InputOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _map = options.Map;
        _actions.Add(_map);
        _devices = new InputDevices(options.Window);
    }

    /// <summary>The current map: the one given to the constructor or to the last <see cref="SetMap"/> that succeeded.</summary>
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

    /// <summary>Starts a frame: applies one pump's events, in their order, to the state of the keyboard and the mouse.</summary>
    /// <remarks>
    /// <para>
    /// A key press counts once: OS key repeats, and presses of a key that is already down, change nothing. The same goes
    /// for mouse buttons. The other rules are under <see cref="IsKeyDown"/>, <see cref="Mouse"/> and
    /// <see cref="InputOptions.Window"/>. A motion or wheel event with a NaN or an infinite value is ignored, and so is
    /// every kind of event the service doesn't use.
    /// </para>
    /// <para>
    /// When the input window loses the focus, gets it back or is restored, everything held is released at that place in
    /// the order. While it doesn't have the focus, presses, motion and wheel amounts are ignored.
    /// </para>
    /// <para>Allocates nothing, whatever the size of the batch.</para>
    /// </remarks>
    /// <param name="events">
    /// The events of one pump. Read here and not kept, so the platform can pump again after this returns.
    /// </param>
    /// <param name="frameDelta">The time since the last frame, zero or more. Checked, and not used yet.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="frameDelta"/> is negative. No event was applied, the frame doesn't count, and a skip noted by
    /// <see cref="MarkBatchesSkipped"/> still stands.
    /// </exception>
    public void BeginFrame(PlatformEventBatch events, TimeSpan frameDelta)
    {
        _owner.ThrowIfNotCurrentThread("InputService.BeginFrame");
        ArgumentOutOfRangeException.ThrowIfLessThan(frameDelta, TimeSpan.Zero);
        NoActions listener = default;
        _devices.Apply(events, ref listener);
        _frameCount++;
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
    /// An action name the service has had keeps its id, and a new one gets the next id. The whole map is checked before
    /// anything changes, so after an exception the service has the map, the names and the ids it had. Setting the current
    /// map again is allowed and changes nothing. Allocates.
    /// </remarks>
    /// <param name="map">The new map. Kept, not copied: a map is immutable, and services can share one.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The map has an action name with another kind than an earlier map of the service gave it, which the typed ids
    /// already given out can't take, or it would take the service past 65,536 different action names over its life. The
    /// message names the action.
    /// </exception>
    public void SetMap(InputMap map)
    {
        _owner.ThrowIfNotCurrentThread("InputService.SetMap");
        ArgumentNullException.ThrowIfNull(map);
        _actions.Add(map);
        _map = map;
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

    // TODO(#859): evaluate the actions bound to the control here. Until then nothing needs the changes, only the state.
    private readonly struct NoActions : IControlListener
    {
        public void KeyChanged(Scancode scancode, Keycode keycode, bool isDown)
        {
        }

        public void ButtonChanged(MouseButton button, bool isDown)
        {
        }
    }
}
