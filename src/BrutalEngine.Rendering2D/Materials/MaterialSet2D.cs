using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials.Internal;
using static System.FormattableString;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// The 2D materials of one <see cref="Renderer2D"/> (docs/design/rendering2d-materials.md, section 1).
/// </summary>
/// <remarks>
/// <para>
/// The set makes the materials that sprites name by their <see cref="MaterialHandle"/>, and finds them by it. Nothing public
/// makes one yet, and nothing draws with one: <see cref="Renderer2D.Prepare"/> still refuses every handle but
/// <see langword="default"/>, with a set as without one. The set makes the shaders of materials too
/// (<see cref="CreateShader"/>).
/// </para>
/// <para>
/// Ownership: the caller of <see cref="Create"/> owns the set and disposes it before the renderer. A renderer that is
/// disposed first disposes its set, and logs a warning. A renderer has one set at a time: another can be created once the
/// first is disposed. Whoever has a material or a shader made disposes it. The set disposes those that are left with
/// itself: the materials, the newest first, then the shaders.
/// </para>
/// <para>
/// Threading: the set belongs to the renderer's thread. Every instance member checks that first, <see cref="Dispose"/>
/// included, and throws <see cref="WrongThreadException"/> naming the member; then every one but <see cref="Dispose"/>
/// throws <see cref="ObjectDisposedException"/> once the set is disposed.
/// </para>
/// <para>
/// Device loss: <see cref="GraphicsDevice.Recover"/> disposes every material and shader of the set as it starts, and the
/// set logs one warning with their numbers if there were any. The set stays, and new ones can be made once the device is
/// back; an old handle finds none of them. Until then nothing changes, except that the set can't make a shader.
/// </para>
/// </remarks>
public sealed class MaterialSet2D : IDisposable
{
    private readonly ThreadAffinity _owner;
    private readonly Renderer2D _renderer;
    private readonly GraphicsDevice _device;
    private readonly LinkedList<Shader2D> _shaders = new();
    private GpuOwnerRegistration? _registration;
    private bool _disposed;

    // On the renderer's thread, which Create has checked.
    private MaterialSet2D(Renderer2D renderer, LogCategory log, int maxMaterials)
    {
        _owner = ThreadAffinity.CurrentThread();
        _renderer = renderer;
        _device = renderer.Device;
        Log = log;
        Table = new MaterialTable<Material>(maxMaterials);
    }

    /// <summary>The renderer the set was created for.</summary>
    /// <value><see cref="MaterialSet2DOptions.Renderer"/>; not owned.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the renderer's.</exception>
    /// <exception cref="ObjectDisposedException">The set is disposed, by its caller or by its renderer.</exception>
    public Renderer2D Renderer
    {
        get
        {
            ThrowIfUnusable("MaterialSet2D.Renderer");
            return _renderer;
        }
    }

    /// <summary>Gets how many materials and shaders the set has now. Allocates nothing.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the renderer's.</exception>
    /// <exception cref="ObjectDisposedException">The set is disposed, by its caller or by its renderer.</exception>
    public MaterialSet2DStatistics Statistics
    {
        get
        {
            ThrowIfUnusable("MaterialSet2D.Statistics");
            return Counts;
        }
    }

    private MaterialSet2DStatistics Counts => new() { Materials = Table.Count, Shaders = _shaders.Count };

    /// <summary>The category the set's messages go to.</summary>
    internal LogCategory Log { get; }

    /// <summary>The live materials by their handles.</summary>
    internal MaterialTable<Material> Table { get; }

    /// <summary>
    /// The live material made last, or <see langword="null"/>. <see cref="Material.Older"/> leads from it to the others.
    /// </summary>
    internal Material? Newest { get; private set; }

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

        // The link comes last: the logger and the registration can throw.
        MaterialSet2D set = new(renderer, options.Logger?.CreateCategory("Rendering2D.Materials") ?? renderer.Log, options.MaxMaterials);
        set._registration = set._device.RegisterOwner(new DeviceOwner(set));
        renderer.Materials = set;
        return set;
    }

    /// <summary>Makes a shader from a cooked one, for the materials of this set.</summary>
    /// <param name="payload">The cooked shader, an <c>SHDR</c> payload. Only read during the call.</param>
    /// <param name="name">The name that messages give the shader, 1 to 64 characters. It needn't be unique.</param>
    /// <returns>
    /// The shader, owned by the caller; or the first of these errors, with nothing made:
    /// <list type="bullet">
    /// <item><see cref="ErrorKind.Unavailable"/> while the device is lost.</item>
    /// <item>
    /// <see cref="ErrorKind.InvalidData"/> for a payload that breaks a rule of its format, and
    /// <see cref="ErrorKind.Unsupported"/> for a newer version. The message starts with the shader's name.
    /// </item>
    /// <item>The device's own error when it can't make a shader module, unchanged.</item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// Load-time work, which allocates. The shader has a GPU shader module for each entry point. Of the code only the length
    /// and the first word are checked, so load shaders from the game's own packs only.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the renderer's.</exception>
    /// <exception cref="ObjectDisposedException">The set is disposed, or the device is.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or longer than 64 characters.</exception>
    public Result<Shader2D> CreateShader(ReadOnlySpan<byte> payload, string name)
    {
        ThrowIfUnusable("MaterialSet2D.CreateShader");
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length is 0 or > MaterialOptionsCheck.MaxNameLength)
        {
            throw new ArgumentException(
                Invariant($"The name has {name.Length} characters, but it must have 1 to {MaterialOptionsCheck.MaxNameLength}."), nameof(name));
        }

        if (_device.IsLost)
        {
            return new EngineError(
                ErrorKind.Unavailable, "MaterialSet2D.CreateShader: the device is lost. Recover it before creating a shader.");
        }

        Result<ShaderPayload> read = ShaderPayload.Read(payload);
        if (!read.TryGetValue(out ShaderPayload? content))
        {
            return new EngineError(read.Error.Kind, $"Shader '{Shader2D.Shown(name)}': {read.Error.Message}");
        }

        // The modules come last, so that nothing after them can fail.
        ShaderModules modules = new(_device, content.EntryPoints.Length);
        Shader2D shader = new(
            name, content.EntryPoints, content.Bindings, content.PushConstantSize, content.PushConstantStages, this, modules);
        if (modules.Make(name, payload, content).TryGetError(out EngineError error))
        {
            return error;
        }

        _shaders.AddFirst(shader.Node);
        return shader;
    }

    /// <summary>Makes a custom material from a shader of this set.</summary>
    /// <param name="options">The material's options. Its lists are copied.</param>
    /// <returns>
    /// The material with its handle, owned by the caller; or the first of these errors, with nothing made:
    /// <list type="bullet">
    /// <item><see cref="ErrorKind.Unavailable"/> while the device is lost.</item>
    /// <item><see cref="ErrorKind.Unsupported"/> for a built-in text kind, which can't be made yet.</item>
    /// <item>
    /// <see cref="ErrorKind.InvalidData"/> when a 2D material can't use the shader in this way. The message names the shader,
    /// the entry point, binding or texture, and the first broken rule of the remarks.
    /// </item>
    /// <item>The device's own error when it can't make an object, unchanged.</item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// <para>
    /// The rules, in this order. The shader has the entry point, for the fragment stage. Its set 0 has at most a texture at
    /// binding 0 and a sampler at binding 1, the renderer's. Its set 1 has at most a uniform buffer at binding 0, textures at
    /// bindings 1 to 4 and a sampler at binding 5, the material's. It has no arrays, no other set and no push constants. A
    /// material with parameters needs the uniform buffer. Each of the material's textures has the name of a texture in set 1.
    /// </para>
    /// <para>
    /// Load-time work, which allocates. The material has a bind group layout with the shader's bindings of set 1, a buffer of
    /// 256 bytes if the shader has the uniform buffer, and a sampler with the material's filter, clamped to the edge, if the
    /// shader has one there. Nothing writes the parameters into the buffer yet, and nothing draws with the material:
    /// <see cref="Renderer2D.Prepare"/> refuses its handle.
    /// </para>
    /// <para>After an error or an exception the set has the materials it had before.</para>
    /// </remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the renderer's, or the options' shader belongs to another one.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The set, the options' shader or the device is disposed.</exception>
    /// <exception cref="ArgumentException">
    /// The options have a mistake. The message names the first one, with the option and the entry it is in. A missing option is
    /// an <see cref="ArgumentNullException"/>, and an undefined kind, blend or filter an
    /// <see cref="ArgumentOutOfRangeException"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="MaterialSet2DOptions.MaxMaterials"/> materials are live, or the handles are used up; the message says which.
    /// </exception>
    public Result<Material> CreateMaterial(MaterialOptions2D options)
    {
        (MaterialParameter2D[] parameters, MaterialTextureEntry[] textures) = Check("MaterialSet2D.CreateMaterial", options);
        if (_device.IsLost)
        {
            return new EngineError(
                ErrorKind.Unavailable, "MaterialSet2D.CreateMaterial: the device is lost. Recover it before creating a material.");
        }

        if (options.Kind != MaterialKind.Custom)
        {
            return new EngineError(
                ErrorKind.Unsupported, $"MaterialSet2D.CreateMaterial: only custom materials can be made yet, not {options.Kind}.");
        }

        // The check has made sure that there is a shader and that CreateShader made it, so it has modules.
        Shader2D shader = options.Shader!;
        if (ReflectionRules.Problem(shader, options.EntryPoint, parameters.Length != 0, textures) is { } problem)
        {
            return new EngineError(ErrorKind.InvalidData, problem);
        }

        // The objects come last, so that nothing after them can fail: the check has made room for the material.
        MaterialGpuObjects gpuObjects = new(_device, shader.Modules!);
        Material material = new(this, options, parameters, textures, gpuObjects);
        return gpuObjects.Make(shader, options.Name, options.Filter).TryGetError(out EngineError error) ? error : Attach(material);
    }

    /// <summary>Finds a material by its handle.</summary>
    /// <param name="handle">The handle.</param>
    /// <param name="material">The material, or <see langword="null"/> when this returns <see langword="false"/>.</param>
    /// <returns>
    /// <see langword="false"/> for <see langword="default"/>, the built-in sprite material, which isn't in the set, and for a
    /// handle whose material is disposed, also once another material has its place.
    /// </returns>
    /// <remarks>
    /// Allocates nothing. A handle doesn't say which set it is from, and those of two sets can be equal: for a handle of another
    /// set this finds the material that has the same handle here, if there is one.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the renderer's.</exception>
    /// <exception cref="ObjectDisposedException">The set is disposed, by its caller or by its renderer.</exception>
    public bool TryGet(MaterialHandle handle, [NotNullWhen(true)] out Material? material)
    {
        ThrowIfUnusable("MaterialSet2D.TryGet");
        return Table.TryGet(handle, out material);
    }

    /// <summary>
    /// Makes a material of any kind without GPU objects, which the caller owns. The tests of the options and of the handles
    /// use it: neither depends on a shader's content.
    /// </summary>
    /// <param name="options">The material's options. Its lists are copied.</param>
    /// <returns>The material, with its handle.</returns>
    /// <remarks>After an exception the set has the materials it had before.</remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the renderer's, or the options' shader belongs to another one.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The set is disposed, or the options' shader is.</exception>
    /// <exception cref="ArgumentException">
    /// The options have a mistake, as <see cref="MaterialOptionsCheck.Check"/> says; the message names the first one.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="MaterialSet2DOptions.MaxMaterials"/> materials are live, or the handles are used up; the message says which.
    /// </exception>
    internal Material Add(MaterialOptions2D options)
    {
        (MaterialParameter2D[] parameters, MaterialTextureEntry[] textures) = Check("MaterialSet2D.Add", options);
        return Attach(new Material(this, options, parameters, textures));
    }

    /// <summary>Lets go of a material that is disposed, once its GPU objects are gone.</summary>
    /// <param name="material">The material, which this set made.</param>
    internal void Forget(Material material) => Newest = material.Detach(Newest);

    /// <summary>
    /// Disposes the set with the materials and shaders that are left in it, and takes it from its renderer, which can then
    /// have another. Later calls do nothing; every other member then throws.
    /// </summary>
    /// <remarks>Works on a lost device, and after the device's own disposal.</remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the renderer's, even when the set is already disposed.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The device had no memory to keep an object for later. The set is disposed, and another call goes on with the rest.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("MaterialSet2D.Dispose");
        _disposed = true;
        DisposeAll();

        // It can have another set by now.
        if (_renderer.Materials == this)
        {
            _renderer.Materials = null;
        }

        _registration?.Dispose();
    }

    // Everything that can throw before a material is made, and the copies of its lists.
    private (MaterialParameter2D[] Parameters, MaterialTextureEntry[] Textures) Check(string apiName, MaterialOptions2D options)
    {
        ThrowIfUnusable(apiName);
        (MaterialParameter2D[], MaterialTextureEntry[]) lists = MaterialOptionsCheck.Check(options, this);

        // Reading the lists runs the caller's code, which can dispose the set.
        ThrowIfUnusable(apiName);
        Table.EnsureRoom();
        return lists;
    }

    private Material Attach(Material material)
    {
        material.Attach(Table.Add(material), Newest);
        Newest = material;
        return material;
    }

    private void DisposeAll()
    {
        Material? next;
        for (Material? material = Newest; material is not null; material = next)
        {
            next = material.Older;
            material.Dispose();
        }

        LinkedListNode<Shader2D>? nextShader;
        for (LinkedListNode<Shader2D>? shader = _shaders.First; shader is not null; shader = nextShader)
        {
            nextShader = shader.Next;
            shader.Value.Dispose();
        }
    }

    // A recovery has started: the device discards every object itself, so nothing here calls it.
    private void EndAll()
    {
        MaterialSet2DStatistics ended = Counts;
        for (Material? material = Newest; material is not null; material = material.Older)
        {
            material.ForgetGpuObjects();
        }

        foreach (Shader2D shader in _shaders)
        {
            shader.Modules?.Forget();
        }

        DisposeAll();

        // Last, because it can throw.
        if (ended != default)
        {
            Log.Warning($"The device was lost, which ended what the material set had: {ended.Materials} materials and {ended.Shaders} shaders. Make them again.");
        }
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    // The set's side of a device loss, kept out of its public type.
    private sealed class DeviceOwner(MaterialSet2D set) : IGpuResourceOwner
    {
        public void OnDeviceLost(GraphicsDevice device) => set.EndAll();

        public Result OnDeviceRecreated(GraphicsDevice device) => Result.Success;
    }
}
