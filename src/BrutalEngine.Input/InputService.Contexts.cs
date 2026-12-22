using System;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

// The contexts.
public sealed partial class InputService
{
    private readonly ContextTable _contexts = new();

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
}
