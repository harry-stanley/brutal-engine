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
/// Threading: the thread that creates the service owns it. Every member throws <see cref="WrongThreadException"/>
/// naming it when called from another thread, in every build, before it checks its arguments.
/// </para>
/// <para>
/// The constructor allocates. No other member does, except when it throws. The service holds no native resource, so there
/// is nothing to dispose.
/// </para>
/// </remarks>
public sealed class InputService
{
    // The last token's counter. A token is unique in the process until 2^32 of them have been given out.
    private static int _lastToken;

    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly ActionTable _actions = new();
    private readonly uint _token = NextToken(ref _lastToken);
    private readonly InputMap _map;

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

    /// <summary>The map the service was created with.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public InputMap Map
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.Map");
            return _map;
        }
    }

    /// <summary>Looks up a button action by name.</summary>
    /// <param name="name">The action's name.</param>
    /// <returns>The action's id: the same one on every call.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The map doesn't have the name, or its action is of another kind. The message says which, and names the lookup
    /// for that kind.
    /// </exception>
    public ButtonAction GetButton(string name) => new(Find(name, ActionKind.Button, "InputService.GetButton"));

    /// <summary>Looks up a 1D axis action by name.</summary>
    /// <param name="name">The action's name.</param>
    /// <returns>The action's id: the same one on every call.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The map doesn't have the name, or its action is of another kind. The message says which, and names the lookup
    /// for that kind.
    /// </exception>
    public Axis1DAction GetAxis1D(string name) => new(Find(name, ActionKind.Axis1D, "InputService.GetAxis1D"));

    /// <summary>Looks up a 2D axis action by name.</summary>
    /// <param name="name">The action's name.</param>
    /// <returns>The action's id: the same one on every call.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The map doesn't have the name, or its action is of another kind. The message says which, and names the lookup
    /// for that kind.
    /// </exception>
    public Axis2DAction GetAxis2D(string name) => new(Find(name, ActionKind.Axis2D, "InputService.GetAxis2D"));

    /// <summary>Looks up an action of any kind by name, without throwing when there is none.</summary>
    /// <param name="name">The action's name.</param>
    /// <param name="action">
    /// The action's untyped id, the one its typed id wraps, or <c>default(ActionId)</c> when this returns
    /// <see langword="false"/>.
    /// </param>
    /// <returns><see langword="true"/> when the map has the name.</returns>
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
    /// <returns>The action's name.</returns>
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
            // Each lookup is named after its kind. The name is one the map has, so it's short and has nothing to escape.
            throw new ArgumentException(
                $"Action '{name}' is of kind {actual}, not {kind}: look it up with InputService.Get{actual}.", nameof(name));
        }

        return new ActionId(slot, _token, actual);
    }
}
