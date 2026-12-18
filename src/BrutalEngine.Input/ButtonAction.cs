namespace BrutalEngine.Input;

/// <summary>Identifies a button action: the typed id a game reads a button through.</summary>
/// <remarks>
/// <para>
/// Wraps the untyped <see cref="ActionId"/> of an action of kind <see cref="ActionKind.Button"/>. Its type fixes the
/// kind, so code that takes a <see cref="ButtonAction"/> can't be handed an axis action. There is no public
/// constructor: code outside this library can only make <c>default(ButtonAction)</c>, whose <see cref="Id"/> is
/// <c>default(ActionId)</c> and identifies no action.
/// </para>
/// <para>
/// Equality compares <see cref="Id"/>. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct ButtonAction
{
    /// <summary>Creates the typed id of an action of kind <see cref="ActionKind.Button"/>.</summary>
    /// <param name="id">The action's untyped id.</param>
    /// <exception cref="System.ArgumentException">
    /// <paramref name="id"/> is <c>default(ActionId)</c>, or its <see cref="ActionId.Kind"/> isn't
    /// <see cref="ActionKind.Button"/>.
    /// </exception>
    internal ButtonAction(ActionId id) => Id = ActionId.RequireKind(id, ActionKind.Button, nameof(id));

    /// <summary>The action's untyped id: the one this typed id was made from.</summary>
    public ActionId Id { get; }
}
