using System;

namespace BrutalEngine.Input;

/// <summary>
/// Identifies one action of an input service, whatever its kind: the untyped id that rebinding, conflict checks and
/// user bindings work with.
/// </summary>
/// <remarks>
/// <para>
/// An id holds the action's 16-bit slot in its service's action table, the service's 32-bit token and the action's
/// <see cref="Kind"/>: 7 bytes, 8 with padding. Token <c>0</c> never belongs to a service, so <c>default(ActionId)</c>
/// identifies no action (<see cref="IsDefault"/>). There is no public constructor: code outside this library can only
/// make <c>default(ActionId)</c>.
/// </para>
/// <para>
/// A game reads an action through its typed id (<see cref="ButtonAction"/>, <see cref="Axis1DAction"/>,
/// <see cref="Axis2DAction"/>), each of which wraps an <see cref="ActionId"/> of the matching kind.
/// </para>
/// <para>
/// Equality compares the slot, the token and the kind. Immutable and safe to use from any thread. No member allocates,
/// except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct ActionId
{
    // Declared largest first. Sequential layout then places the token at offset 0, the slot at 4 and the kind at 6:
    // 7 bytes, 8 with padding. Declared slot, token, kind, the struct would be 12 bytes.
    private readonly uint _token;
    private readonly ushort _slot;
    private readonly ActionKind _kind;

    /// <summary>Creates an id. Only the issuing service calls it, with its own non-zero token.</summary>
    /// <param name="slot">The action's slot in the service's action table.</param>
    /// <param name="token">The issuing service's token. <c>0</c> makes a default id.</param>
    /// <param name="kind">The action's kind.</param>
    internal ActionId(ushort slot, uint token, ActionKind kind)
    {
        _slot = slot;
        _token = token;
        _kind = kind;
    }

    /// <summary>The kind of value the action produces. <see cref="ActionKind.Button"/> for <c>default(ActionId)</c>.</summary>
    public ActionKind Kind => _kind;

    /// <summary>
    /// <see langword="true"/> for <c>default(ActionId)</c>, which identifies no action: the id's token is <c>0</c>,
    /// which never belongs to a service. Every id a service issues is not default, whatever its slot.
    /// </summary>
    public bool IsDefault => _token == 0;

    /// <summary>The action's slot in its service's action table.</summary>
    internal ushort Slot => _slot;

    /// <summary>The token of the service that issued the id. <c>0</c> for a default id.</summary>
    internal uint Token => _token;

    /// <summary>Returns <paramref name="id"/> when it is an id of <paramref name="kind"/>: the typed ids' check.</summary>
    /// <param name="id">The id to check.</param>
    /// <param name="kind">The kind the caller requires.</param>
    /// <param name="paramName">The caller's parameter name, reported by the exception.</param>
    /// <returns><paramref name="id"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="id"/> is default (checked first), or its kind isn't <paramref name="kind"/>.
    /// </exception>
    internal static ActionId RequireKind(ActionId id, ActionKind kind, string paramName)
    {
        if (id.IsDefault)
        {
            throw new ArgumentException(
                $"The action id is default(ActionId), which identifies no action; a {kind} action is required.",
                paramName);
        }

        if (id._kind != kind)
        {
            throw new ArgumentException($"The action id is for a {id._kind} action; a {kind} action is required.", paramName);
        }

        return id;
    }
}
