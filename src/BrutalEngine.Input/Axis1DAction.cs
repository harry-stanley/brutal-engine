namespace BrutalEngine.Input;

/// <summary>Identifies a 1D axis action: the typed id a game reads a one-dimensional axis through.</summary>
/// <remarks>
/// <para>
/// Wraps the untyped <see cref="ActionId"/> of an action of kind <see cref="ActionKind.Axis1D"/>. Its type fixes the
/// kind, so code that takes an <see cref="Axis1DAction"/> can't be handed a button or a 2D axis action. There is no
/// public constructor: code outside this library can only make <c>default(Axis1DAction)</c>, whose <see cref="Id"/> is
/// <c>default(ActionId)</c> and identifies no action.
/// </para>
/// <para>
/// Equality compares <see cref="Id"/>. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct Axis1DAction
{
    /// <summary>Creates the typed id of an action of kind <see cref="ActionKind.Axis1D"/>.</summary>
    /// <param name="id">The action's untyped id.</param>
    /// <exception cref="System.ArgumentException">
    /// <paramref name="id"/> is <c>default(ActionId)</c>, or its <see cref="ActionId.Kind"/> isn't
    /// <see cref="ActionKind.Axis1D"/>.
    /// </exception>
    internal Axis1DAction(ActionId id) => Id = ActionId.RequireKind(id, ActionKind.Axis1D, nameof(id));

    /// <summary>The action's untyped id: the one this typed id was made from.</summary>
    public ActionId Id { get; }
}
