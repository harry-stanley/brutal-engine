using System;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// The settings of a <see cref="MaterialSet2D"/>: the renderer it belongs to, its logger and its limit
/// (docs/design/rendering2d-materials.md, section 1).
/// </summary>
/// <remarks>
/// An immutable record that any thread may read; the renderer it names stays bound to its own thread. Setting a property
/// checks nothing: <see cref="MaterialSet2D.Create"/> checks the values.
/// </remarks>
public sealed record MaterialSet2DOptions
{
    /// <summary>The renderer that will draw with the set's materials. Not owned: dispose the set before it.</summary>
    /// <value>Required; must not be <see langword="null"/>. It can have one set at a time, on its own thread.</value>
    public required Renderer2D Renderer { get; init; }

    /// <summary>The logger of the set's messages, which go to its <c>Rendering2D.Materials</c> category. Not owned.</summary>
    /// <value>
    /// <see langword="null"/> by default: the messages then go to the <c>Rendering2D</c> category of the renderer's logger.
    /// </value>
    public Logger? Logger { get; init; }

    /// <summary>The number of materials that may be live at once.</summary>
    /// <value>4,096 by default; from 1 to 65,535.</value>
    /// <remarks>One more can't be made until another is disposed: <see cref="MaterialSet2D.CreateMaterial"/> throws.</remarks>
    public int MaxMaterials { get; init; } = 4096;

    /// <summary>Throws if an option is missing or outside its documented range; returns normally otherwise.</summary>
    /// <remarks>Reads no member of the renderer, so any thread may call it.</remarks>
    /// <exception cref="ArgumentNullException"><see cref="Renderer"/> is <see langword="null"/>. The message names it.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="MaxMaterials"/> is outside its range. The message names it and
    /// <see cref="ArgumentOutOfRangeException.ActualValue"/> is its value.
    /// </exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (Renderer is null)
        {
            throw new ArgumentNullException(Parameter, "MaterialSet2DOptions.Renderer must not be null.");
        }

        if (MaxMaterials is < 1 or > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, MaxMaterials, "MaterialSet2DOptions.MaxMaterials must be from 1 to 65,535.");
        }
    }
}
