using System;
using System.Collections.Generic;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

// The context stack.
public sealed partial class InputService
{
    /// <summary>The most contexts in the stack.</summary>
    internal const int MaxContextDepth = 16;

    private readonly ContextTable _contexts = new();

    // Slots of the context table, the bottom first. The capacity is the limit, so a push doesn't allocate.
    private readonly List<int> _stack = new(MaxContextDepth);

    // The slots of the current map's contexts, in the map's order: an index in here is a context's place in the map.
    private int[] _mapContexts;

    /// <summary>The number of contexts in the stack, 0 to 16.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public int ContextDepth
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.ContextDepth");
            return _stack.Count;
        }
    }

    /// <summary>Looks up a context by name.</summary>
    /// <param name="name">The context's name, in the current map or an earlier one.</param>
    /// <returns>The context's id: the same one on every call.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">No map of the service has the name.</exception>
    public InputContextId GetContext(string name)
    {
        _owner.ThrowIfNotCurrentThread("InputService.GetContext");
        ArgumentNullException.ThrowIfNull(name);
        return _contexts.TryFind(name, out int slot)
            ? new InputContextId((ushort)slot, _token)
            : throw new ArgumentException($"Input map '{_map.Name}' has no context '{InputMessageText.Quote(name)}'.", nameof(name));
    }

    /// <summary>The name of a context, from its id.</summary>
    /// <param name="context">An id this service gave out.</param>
    /// <returns>The name the context has in the service's maps.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="context"/> is <c>default(InputContextId)</c>, or another service gave it out. The message says which.
    /// </exception>
    public string GetName(InputContextId context)
    {
        _owner.ThrowIfNotCurrentThread("InputService.GetName");
        return _contexts.NameOf(SlotOf(context, nameof(context)));
    }

    /// <summary>Puts a context on top of the stack, so that its actions count: when a menu opens, for example.</summary>
    /// <remarks>
    /// <para>
    /// The change applies at the call and shows at the next <see cref="BeginFrame"/>: <see cref="Frame"/> keeps what it read
    /// until then. A <see cref="BeginFixedStep"/> before that already works out the axes of the new stack.
    /// </para>
    /// <para>
    /// A key or mouse button that is down at the call does nothing in this context until it has been released and pressed
    /// again, not even as a modifier. So the key that opens a menu never presses something in it.
    /// </para>
    /// <para>
    /// The contexts below stay in the stack, and this one takes controls away from them: those that its actions bind, unless
    /// they have <see cref="InputActionDefinition.PassThrough"/>, every key when it has
    /// <see cref="InputContextDefinition.TextEntry"/>, and everything when it has
    /// <see cref="InputContextDefinition.BlocksLowerContexts"/>. A button of theirs that only such a control held has its
    /// release edge in the next frame. What this context leaves goes on working below it, also when it is held.
    /// </para>
    /// <para>
    /// Motion, wheel amounts and the part of a wheel notch belong to the mouse and not to a context. So in the next fixed step
    /// an axis of this context reads all the motion that no step has had yet, that from before the call too. Call
    /// <see cref="Rebase"/> after the push if the context should start without it. That starts every context over: what is
    /// held stops counting in the contexts below too, and presses that no step has had yet are lost. Allocates nothing.
    /// </para>
    /// </remarks>
    /// <param name="context">A context of the current map that isn't in the stack.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="context"/> is <c>default(InputContextId)</c>, or another service gave it out. The message says which.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The current map lacks the context, the context is in the stack already, or the stack has 16. The stack is unchanged.
    /// </exception>
    public void PushContext(InputContextId context)
    {
        _owner.ThrowIfNotCurrentThread("InputService.PushContext");
        int slot = SlotOf(context, nameof(context));
        int place = PlaceOf(slot);
        string? problem =
            place < 0 ? "isn't in the current map"
            : _stack.Contains(slot) ? "is already in the stack"
            : _stack.Count == MaxContextDepth ? "would be the 17th in the stack, which holds at most 16"
            : null;
        if (problem is not null)
        {
            throw new InvalidOperationException($"Can't push: context '{_contexts.NameOf(slot)}' {problem}.");
        }

        _stack.Add(slot);
        GiveStackTo(_evaluator);
    }

    /// <summary>Takes the top context off the stack, so that its actions no longer count: when a menu closes, for example.</summary>
    /// <remarks>
    /// <para>
    /// The change applies at the call and shows at the next <see cref="BeginFrame"/>: <see cref="Frame"/> keeps what it read
    /// until then. In that frame a button of the context that was still pressed has its release edge, and from then on every
    /// action of the context reads idle. In a <see cref="BeginFixedStep"/> before that frame the context's axes already read 0,
    /// while a button that was pressed still reads as pressed.
    /// </para>
    /// <para>
    /// A context that is pushed back before the next frame starts over all the same: its buttons have the release edge, and it
    /// ignores what is down.
    /// </para>
    /// <para>
    /// The contexts below see the controls again that this one took from them. A key or mouse button among these that is down
    /// at the call does nothing there until it has been released and pressed again. So the key that closes a menu never does
    /// something in the game as well.
    /// </para>
    /// <para>
    /// The presses and releases of the context's actions that no fixed step has had yet still reach the next one: they
    /// happened while the context was in the stack.
    /// </para>
    /// <para>The last context can be popped too. With an empty stack every action reads idle. Allocates nothing.</para>
    /// </remarks>
    /// <param name="expectedTop">
    /// The context that the caller takes to be on top, so that pushes and pops in the wrong order show at once.
    /// </param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="expectedTop"/> is <c>default(InputContextId)</c>, or another service gave it out. The message says which.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="expectedTop"/> isn't the top of the stack, or the stack is empty. The stack is unchanged.
    /// </exception>
    public void PopContext(InputContextId expectedTop)
    {
        _owner.ThrowIfNotCurrentThread("InputService.PopContext");
        int slot = SlotOf(expectedTop, nameof(expectedTop));
        if (_stack.Count == 0 || _stack[^1] != slot)
        {
            string top = _stack.Count == 0 ? "empty" : $"'{_contexts.NameOf(_stack[^1])}'";
            throw new InvalidOperationException($"Can't pop: context '{_contexts.NameOf(slot)}' isn't the top of the stack, which is {top}.");
        }

        _stack.RemoveAt(_stack.Count - 1);
        GiveStackTo(_evaluator);
    }

    /// <summary>Whether a context is in the stack, at any depth.</summary>
    /// <param name="context">An id this service gave out.</param>
    /// <returns><see langword="true"/> when it is. Never for a context that the current map lacks.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="context"/> is <c>default(InputContextId)</c>, or another service gave it out. The message says which.
    /// </exception>
    public bool IsContextActive(InputContextId context)
    {
        _owner.ThrowIfNotCurrentThread("InputService.IsContextActive");
        return _stack.Contains(SlotOf(context, nameof(context)));
    }

    /// <summary>The context at a place in the stack.</summary>
    /// <param name="depth">The place: 0 is the bottom, <see cref="ContextDepth"/> - 1 the top.</param>
    /// <returns>The context's id.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="depth"/> is negative, or at least <see cref="ContextDepth"/>.
    /// </exception>
    public InputContextId GetContextAt(int depth)
    {
        _owner.ThrowIfNotCurrentThread("InputService.GetContextAt");
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(depth, _stack.Count);
        return new InputContextId((ushort)_stack[depth], _token);
    }

    private int SlotOf(InputContextId context, string paramName)
    {
        // The service's token is never 0, so this refuses a default id too.
        if (context.Token != _token)
        {
            throw new ArgumentException(
                context.IsDefault
                    ? "The context id is default(InputContextId), which identifies no context."
                    : "The context id was given out by another input service; an id works only with the service it came from.",
                paramName);
        }

        return context.Slot;
    }

    // Negative when the current map lacks the context.
    private int PlaceOf(int slot) => Array.IndexOf(_mapContexts, slot);

    // Drops the contexts the current map lacks. A stack that loses all it had starts over with the map's first one, or a
    // renamed context would leave the game without input.
    private void KeepContextsOfMap()
    {
        if (_stack.RemoveAll(slot => PlaceOf(slot) < 0) > 0 && _stack.Count == 0)
        {
            _stack.Add(_mapContexts[0]);
        }
    }

    // An empty stack while a rebind listens, so that every action reads idle and what is held then has to be pressed again.
    private void GiveStackTo(ActionEvaluator evaluator)
    {
        Span<int> places = stackalloc int[MaxContextDepth];
        int count = IsListening ? 0 : _stack.Count;
        for (int depth = 0; depth < count; depth++)
        {
            places[depth] = PlaceOf(_stack[depth]);
        }

        evaluator.SetStack(places[..count]);
    }

    // An evaluator of the current map with the current stack, in which nothing that is down counts.
    private ActionEvaluator CreateEvaluator(InputMapDefinition bindings)
    {
        ActionEvaluator evaluator = new(bindings, _actions);
        GiveStackTo(evaluator);
        evaluator.Rebase(_devices.Mouse.Position);
        return evaluator;
    }
}
