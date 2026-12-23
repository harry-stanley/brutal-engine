namespace BrutalEngine.Input;

/// <summary>Identifies one input context of an <see cref="InputService"/>.</summary>
/// <remarks>
/// <para>
/// An id holds the context's 16-bit slot in its service's context table and the service's 32-bit token: 6 bytes, 8 with
/// padding. Token <c>0</c> never belongs to a service, so <c>default(InputContextId)</c> identifies no context
/// (<see cref="IsDefault"/>). Get one from <see cref="InputService.GetContext"/>: code outside this library can only make
/// <c>default(InputContextId)</c>.
/// </para>
/// <para>
/// Equality compares the slot and the token. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct InputContextId
{
    private readonly uint _token;
    private readonly ushort _slot;

    /// <summary>Creates an id. Only the issuing service calls it, with its own non-zero token.</summary>
    /// <param name="slot">The context's slot in the service's context table.</param>
    /// <param name="token">The issuing service's token. <c>0</c> makes a default id.</param>
    internal InputContextId(ushort slot, uint token)
    {
        _slot = slot;
        _token = token;
    }

    /// <summary>
    /// <see langword="true"/> for <c>default(InputContextId)</c>, which identifies no context. Every id a service gives out
    /// is not default.
    /// </summary>
    public bool IsDefault => _token == 0;

    /// <summary>The context's slot in its service's context table.</summary>
    internal ushort Slot => _slot;

    /// <summary>The token of the service that issued the id. <c>0</c> for a default id.</summary>
    internal uint Token => _token;
}
