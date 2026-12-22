namespace BrutalEngine.Platform;

/// <summary>A connected gamepad: its id, its name and type, and whether it can rumble.</summary>
/// <remarks>
/// <para>
/// The platform builds these when a gamepad is connected and again when its button mapping changes, so a value is a
/// snapshot: the gamepad may have been unplugged since.
/// </para>
/// <para>
/// Init-only properties rather than positional parameters, so properties can be added without breaking construction.
/// Equality compares every property; <see cref="Name"/> compares ordinally. Immutable and safe to share between
/// threads. Creating one allocates; reading it doesn't. <c>ToString</c> allocates.
/// </para>
/// </remarks>
public sealed record GamepadInfo
{
    /// <summary>The gamepad's id, valid while it stays connected. Required.</summary>
    public required GamepadId Id { get; init; }

    /// <summary>
    /// The gamepad's name as the backend reports it, often the product's name; empty if it reports none. Two gamepads of
    /// one model share it. Required.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>The kind of gamepad, for button labels. Default <see cref="GamepadType.Unknown"/>.</summary>
    public GamepadType Type { get; init; }

    /// <summary>The USB vendor id, or 0 (the default) if the backend can't tell.</summary>
    public ushort VendorId { get; init; }

    /// <summary>The USB product id, or 0 (the default) if the backend can't tell.</summary>
    public ushort ProductId { get; init; }

    /// <summary>Whether the gamepad has rumble motors the backend can drive. Default <see langword="false"/>.</summary>
    public bool HasRumble { get; init; }
}
