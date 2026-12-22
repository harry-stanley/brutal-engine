using System;
using System.Threading;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>
/// The input service: it holds the game's input map and gives out the typed ids of the map's actions.
/// </summary>
/// <remarks>
/// <para>
/// A game looks its actions up by name once, at setup, and keeps the ids. Names are compared exactly, case included. An
/// id belongs to the service that gave it out: another service refuses it, even one with the same map. The service
/// doesn't read input yet.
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
    private InputMap _map;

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
}
