using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// The 2D materials of one <see cref="Renderer2D"/> (docs/design/rendering2d-materials.md, section 1).
/// </summary>
/// <remarks>
/// <para>
/// The set will make the materials and shaders that the renderer draws with. Nothing makes one yet, so
/// <see cref="Renderer2D.Prepare"/> still refuses every <see cref="MaterialHandle"/> but <see langword="default"/>, with a set
/// as without one.
/// </para>
/// <para>
/// Ownership: the caller of <see cref="Create"/> owns the set and disposes it before the renderer. A renderer that is
/// disposed first disposes its set, and logs a warning. A renderer has one set at a time: another can be created once the
/// first is disposed.
/// </para>
/// <para>
/// Threading: the set belongs to the renderer's thread. Every instance member checks that first, <see cref="Dispose"/>
/// included, and throws <see cref="WrongThreadException"/> naming the member; then every one but <see cref="Dispose"/>
/// throws <see cref="ObjectDisposedException"/> once the set is disposed.
/// </para>
/// <para>
/// Device loss: the set has no GPU objects yet, so it stays as it is when the device is lost or recovered.
/// </para>
/// </remarks>
public sealed class MaterialSet2D : IDisposable
{
    private readonly ThreadAffinity _owner;
    private readonly Renderer2D _renderer;
    private bool _disposed;

    // On the renderer's thread, which Create has checked.
    private MaterialSet2D(Renderer2D renderer, LogCategory log)
    {
        _owner = ThreadAffinity.CurrentThread();
        _renderer = renderer;
        Log = log;
    }

    /// <summary>The renderer the set was created for.</summary>
    /// <value><see cref="MaterialSet2DOptions.Renderer"/>; not owned.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the renderer's.</exception>
    /// <exception cref="ObjectDisposedException">The set is disposed, by its caller or by its renderer.</exception>
    public Renderer2D Renderer
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("MaterialSet2D.Renderer");
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _renderer;
        }
    }

    /// <summary>The category the set's messages go to.</summary>
    internal LogCategory Log { get; }

    /// <summary>Creates the material set of a renderer, on the renderer's thread.</summary>
    /// <param name="options">The set's settings.</param>
    /// <returns>
    /// The set, owned by the caller; or <see cref="ErrorKind.Unavailable"/> while the renderer's device is lost
    /// (<see cref="GraphicsDevice.Recover"/> it first).
    /// </returns>
    /// <remarks>
    /// Load-time work, which allocates the set. The options are checked first, then the renderer, its device, whether it has
    /// a set, and the logger. After an error or an exception the renderer has the set it had before, or none.
    /// </remarks>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/> or its <see cref="MaterialSet2DOptions.Renderer"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="MaterialSet2DOptions.MaxMaterials"/> is outside its documented range; the message names it.
    /// </exception>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the renderer's. The exception is the renderer's own, so it names a member of
    /// <see cref="Renderer2D"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The renderer, its device or the given logger is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The renderer has a set that isn't disposed. Or the given logger has no <c>Rendering2D.Materials</c> category yet and no
    /// room for one more.
    /// </exception>
    public static Result<MaterialSet2D> Create(MaterialSet2DOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        Renderer2D renderer = options.Renderer;

        // The first member read of the renderer, so a wrong thread and a disposed renderer throw here.
        if (renderer.Device.IsLost)
        {
            return new EngineError(
                ErrorKind.Unavailable, "MaterialSet2D.Create: the device is lost. Recover it before creating a material set.");
        }

        if (renderer.Materials is not null)
        {
            throw new InvalidOperationException(
                "MaterialSet2D.Create: the renderer already has a material set. Dispose that one before creating another.");
        }

        // The link comes last: the logger can throw.
        MaterialSet2D set = new(renderer, options.Logger?.CreateCategory("Rendering2D.Materials") ?? renderer.Log);
        renderer.Materials = set;
        return set;
    }

    /// <summary>
    /// Disposes the set and takes it from its renderer, which can then have another. Later calls do nothing; every other
    /// member then throws.
    /// </summary>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the renderer's, even when the set is already disposed.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("MaterialSet2D.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _renderer.Materials = null;
    }
}
