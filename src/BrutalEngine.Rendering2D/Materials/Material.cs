using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials.Internal;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// A 2D material: which shader sprites are drawn with, and what the shader is given
/// (docs/design/rendering2d-materials.md, section 1).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="MaterialSet2D.CreateMaterial"/> makes a material from <see cref="MaterialOptions2D"/>, and <see cref="Handle"/>
/// is what stands for it in a sprite. Nothing draws with one yet: <see cref="Renderer2D.Prepare"/> refuses its handle. Its
/// parameters and textures can't be read or changed yet either.
/// </para>
/// <para>
/// Ownership: whoever has a material made disposes it. The set disposes those that are left with itself, and all of them when
/// the graphics device recovers from a loss.
/// </para>
/// <para>
/// Threading: a material belongs to its set's thread. Every member checks that first, <see cref="Dispose"/> and
/// <see cref="IsDisposed"/> included, and throws <see cref="WrongThreadException"/> naming the member. After
/// <see cref="Dispose"/> only <see cref="Handle"/>, <see cref="Name"/>, <see cref="IsDisposed"/> and <see cref="Dispose"/>
/// itself still work; the other members throw <see cref="ObjectDisposedException"/>.
/// </para>
/// <para>
/// No member but <see cref="Dispose"/> allocates, except when it throws.
/// </para>
/// </remarks>
public sealed class Material : IDisposable
{
    private readonly ThreadAffinity _owner;
    private readonly MaterialSet2D _set;
    private readonly MaterialOptions2D _options;
    private readonly MaterialParameter2D[] _parameters;
    private readonly MaterialTextureEntry[] _textures;
    private readonly MaterialGpuObjects? _gpuObjects;
    private MaterialHandle _handle;
    private bool _disposed;

    /// <summary>Makes a material without a handle, on the set's thread. The set gives it one.</summary>
    /// <param name="set">The set.</param>
    /// <param name="options">The options, which were checked for this set. Their lists aren't used.</param>
    /// <param name="parameters">The checked parameters. Not copied.</param>
    /// <param name="textures">The checked textures. Not copied.</param>
    /// <param name="gpuObjects">The GPU objects, which the material owns from here on, or <see langword="null"/> for none.</param>
    internal Material(
        MaterialSet2D set,
        MaterialOptions2D options,
        MaterialParameter2D[] parameters,
        MaterialTextureEntry[] textures,
        MaterialGpuObjects? gpuObjects = null)
    {
        _owner = ThreadAffinity.CurrentThread();
        _set = set;

        // Without the caller's lists, which would stay alive with the material.
        _options = options with { Parameters = [], Textures = [] };
        _parameters = parameters;
        _textures = textures;
        _gpuObjects = gpuObjects;
    }

    /// <summary>Gets the handle that stands for the material.</summary>
    /// <value>
    /// Never <see langword="default"/>. It still answers after <see cref="Dispose"/>, but the handle is stale then:
    /// <see cref="MaterialSet2D.TryGet"/> no longer finds it.
    /// </value>
    /// <exception cref="WrongThreadException">The calling thread isn't the set's.</exception>
    public MaterialHandle Handle
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("Material.Handle");
            return _handle;
        }
    }

    /// <summary>Gets the name that messages give the material. It still answers after <see cref="Dispose"/>.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the set's.</exception>
    public string Name
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("Material.Name");
            return _options.Name;
        }
    }

    /// <summary>Gets which fragment shader the material draws with.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the set's.</exception>
    /// <exception cref="ObjectDisposedException">The material is disposed.</exception>
    public MaterialKind Kind => Usable("Material.Kind").Kind;

    /// <summary>Gets how the output combines with the target.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the set's.</exception>
    /// <exception cref="ObjectDisposedException">The material is disposed.</exception>
    public MaterialBlend Blend => Usable("Material.Blend").Blend;

    /// <summary>Gets how a custom material samples its textures. A built-in kind samples in its own way.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the set's.</exception>
    /// <exception cref="ObjectDisposedException">The material is disposed.</exception>
    public Filter Filter => Usable("Material.Filter").Filter;

    /// <summary>Gets the shader of a custom material, or <see langword="null"/> for a built-in kind.</summary>
    /// <value>Not owned: it can have been disposed since the material was made.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the set's.</exception>
    /// <exception cref="ObjectDisposedException">The material is disposed.</exception>
    public Shader2D? Shader => Usable("Material.Shader").Shader;

    /// <summary>Gets the name of the shader's fragment entry point, empty for a built-in kind.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the set's.</exception>
    /// <exception cref="ObjectDisposedException">The material is disposed.</exception>
    public string EntryPoint => Usable("Material.EntryPoint").EntryPoint;

    /// <summary>Gets whether the material is disposed, by <see cref="Dispose"/> or with its set.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the set's.</exception>
    public bool IsDisposed
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("Material.IsDisposed");
            return _disposed;
        }
    }

    /// <summary>The parameters, for a built-in kind all of its own in the order of their slots. No check.</summary>
    internal ReadOnlySpan<MaterialParameter2D> Parameters => _parameters;

    /// <summary>The textures in the order of the options. No check.</summary>
    internal ReadOnlySpan<MaterialTextureEntry> Textures => _textures;

    /// <summary>The live material of the set that was made before this one, or <see langword="null"/>.</summary>
    internal Material? Older { get; private set; }

    private Material? Newer { get; set; }

    /// <summary>
    /// Ends the material, frees its place in the set and destroys its GPU objects: its handle is stale from then on. Calling
    /// it again does nothing.
    /// </summary>
    /// <remarks>
    /// The graphics device keeps each object until the frames that may use it have completed. The GPU objects of a shader that
    /// is disposed go with the last of its materials. Works on a lost device, and after the device's own disposal.
    /// </remarks>
    /// <exception cref="WrongThreadException">The calling thread isn't the set's.</exception>
    /// <exception cref="OutOfMemoryException">
    /// The device had no memory to keep an object for later. The material is disposed and its place is free: another call,
    /// or the set's <see cref="MaterialSet2D.Dispose"/>, destroys the rest.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("Material.Dispose");
        _disposed = true;
        _ = _set.Table.Remove(_handle);

        // The set forgets the material last: if this throws, the set's own Dispose goes on with it.
        _gpuObjects?.Destroy();
        _set.Forget(this);
    }

    /// <summary>Has <see cref="Dispose"/> make no call to the device, whose recovery discards the GPU objects.</summary>
    internal void ForgetGpuObjects() => _gpuObjects?.Forget();

    /// <summary>Gives the material its handle and its place as the set's newest.</summary>
    /// <param name="handle">The handle.</param>
    /// <param name="older">The set's newest until now, or <see langword="null"/>.</param>
    internal void Attach(MaterialHandle handle, Material? older)
    {
        _handle = handle;
        Older = older;
        _ = older?.Newer = this;
    }

    /// <summary>Takes the material out from between its neighbours. Does nothing when it isn't among them any more.</summary>
    /// <param name="newest">The set's newest.</param>
    /// <returns>The set's newest without this one, or <see langword="null"/>.</returns>
    internal Material? Detach(Material? newest)
    {
        _ = Older?.Newer = Newer;
        _ = Newer?.Older = Older;
        Material? left = newest == this ? Older : newest;
        (Older, Newer) = (null, null);
        return left;
    }

    private MaterialOptions2D Usable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _options;
    }
}
