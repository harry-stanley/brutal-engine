using System;
using System.Collections.Generic;
using System.Globalization;

namespace BrutalEngine.Runtime;

/// <summary>
/// Describes a module to the module registry: its unique name, the modules that must start before it, and what a failed
/// start does to the run (docs/design/runtime.md section 3).
/// </summary>
/// <remarks>
/// <para>
/// A module's name and each dependency name are 1 to 64 characters, each an ASCII letter or digit, <c>.</c>, <c>_</c> or
/// <c>-</c> (<c>[A-Za-z0-9._-]{1,64}</c>). Names are compared ordinally, so they are case-sensitive. The setters check
/// their values, including in a <see langword="with"/> expression, and throw before anything is stored.
/// </para>
/// <para>
/// <see cref="DependsOn"/> keeps the list it is given, without copying it, and the registry reads it when it orders the
/// modules. Equality is the record's: it compares <see cref="Name"/> (ordinal), <see cref="OnStartFailure"/> and
/// <see cref="DependsOn"/> with the list's own <see cref="object.Equals(object)"/>. For arrays and
/// <see cref="List{T}"/> that is reference equality, so two descriptions with equal but separate lists aren't equal; a
/// list type that overrides <see cref="object.Equals(object)"/> decides for itself.
/// </para>
/// <para>
/// An immutable record, safe to share between threads as long as the <see cref="DependsOn"/> list isn't changed. Creating
/// one allocates; reading it doesn't. Its <see cref="object.ToString"/> is the compiler-generated record form.
/// </para>
/// </remarks>
public sealed record ModuleInfo
{
    private const int MaxNameLength = 64;

    /// <summary>The module's name, unique among the registered modules: <c>[A-Za-z0-9._-]{1,64}</c>.</summary>
    /// <exception cref="ArgumentException">
    /// Set to <see langword="null"/> or a string that doesn't match <c>[A-Za-z0-9._-]{1,64}</c>. The message names the
    /// property and quotes the value.
    /// </exception>
    public required string Name
    {
        get;
        init => field = IsValidName(value) ? value : throw new ArgumentException(NameError("ModuleInfo.Name", value), nameof(value));
    }

    /// <summary>
    /// The names of the modules that must start before this one, kept as given (the same instance). Default: an empty
    /// list. Duplicates are allowed; whether each name is registered is checked when the modules are ordered.
    /// </summary>
    /// <exception cref="ArgumentNullException">Set to <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// An entry is <see langword="null"/> or doesn't match <c>[A-Za-z0-9._-]{1,64}</c>. The message names the entry's
    /// index and quotes its value.
    /// </exception>
    public IReadOnlyList<string> DependsOn
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            for (int i = 0; i < value.Count; i++)
            {
                if (!IsValidName(value[i]))
                {
                    string property = string.Create(CultureInfo.InvariantCulture, $"ModuleInfo.DependsOn[{i}]");
                    throw new ArgumentException(NameError(property, value[i]), nameof(value));
                }
            }

            field = value;
        }
    } = [];

    /// <summary>What a failed start does to the run. Default: <see cref="ModuleFailurePolicy.Fatal"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to a value that isn't a <see cref="ModuleFailurePolicy"/> member.</exception>
    public ModuleFailurePolicy OnStartFailure
    {
        get;
        init
        {
            // Unsigned, so negative values are rejected by the same comparison.
            if ((uint)value > (uint)ModuleFailurePolicy.Degradable)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "ModuleInfo.OnStartFailure must be a ModuleFailurePolicy member.");
            }

            field = value;
        }
    } = ModuleFailurePolicy.Fatal;

    private static bool IsValidName(string? name) =>
        name is not null && name.Length is > 0 and <= MaxNameLength && HasOnlyNameCharacters(name);

    private static string NameError(string property, string? name) =>
        $"{property} must be 1 to 64 characters, each an ASCII letter or digit, '.', '_' or '-'; got {(name is null ? "null" : $"'{name}'")}.";

    private static bool HasOnlyNameCharacters(string name)
    {
        foreach (char c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}
