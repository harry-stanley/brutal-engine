using System;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Assets;

/// <summary>The settings of an <see cref="AssetDatabase"/>.</summary>
/// <remarks>
/// An immutable record, safe to use from any thread. Setting a property checks nothing:
/// <see cref="AssetDatabase.Create"/> checks the options it is given.
/// </remarks>
public sealed record AssetDatabaseOptions
{
    /// <summary>
    /// The logger for the database's messages, which will be in the category <c>Assets</c>. The database logs nothing
    /// yet, and never disposes the logger.
    /// </summary>
    /// <value>Required; must not be <see langword="null"/>.</value>
    public required Logger Logger { get; init; }

    /// <summary>Throws if an option is missing; returns normally otherwise. Safe to call from any thread.</summary>
    /// <exception cref="ArgumentNullException"><see cref="Logger"/> is <see langword="null"/>. The message names it.</exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (Logger is null)
        {
            throw new ArgumentNullException(Parameter, "AssetDatabaseOptions.Logger must not be null.");
        }
    }
}
