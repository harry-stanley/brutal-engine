using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using static System.FormattableString;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// The check of a material's options (docs/design/rendering2d-materials.md, section 1, "Which mistake counts first").
/// </summary>
internal static class MaterialOptionsCheck
{
    private const int MaxParameters = 16;
    private const int MaxTextures = 4;

    /// <summary>The most characters of a material's, an entry point's and a shader's name.</summary>
    internal const int MaxNameLength = 64;

    /// <summary>Checks the options and copies their lists. Only the copies are checked, so what is returned is valid.</summary>
    /// <param name="options">The options.</param>
    /// <param name="set">The set that makes the material.</param>
    /// <returns>
    /// The parameters, for a built-in kind all of its own in the order of their slots, and the textures.
    /// </returns>
    /// <remarks>
    /// The first mistake throws, in this order: null members; the name; the kind, the blend and the filter; the shader and
    /// its entry point, and for a built-in kind the textures; the parameters; the textures. In a list the number of entries
    /// comes first, then each entry with all of its rules. The message names the option and an entry's index.
    /// </remarks>
    /// <exception cref="ArgumentNullException">
    /// The options, or their name, entry point, parameters or textures, are <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The kind, the blend or the filter isn't a defined value.</exception>
    /// <exception cref="ObjectDisposedException">The shader of a custom material is disposed.</exception>
    /// <exception cref="WrongThreadException">The shader of a custom material belongs to another thread.</exception>
    /// <exception cref="ArgumentException">Every other mistake.</exception>
    internal static (MaterialParameter2D[] Parameters, MaterialTextureEntry[] Textures) Check(MaterialOptions2D options, MaterialSet2D set)
    {
        ArgumentNullException.ThrowIfNull(options);
        string? missing = options.Name is null ? nameof(options.Name)
            : options.EntryPoint is null ? nameof(options.EntryPoint)
            : options.Parameters is null ? nameof(options.Parameters)
            : options.Textures is null ? nameof(options.Textures)
            : null;
        if (missing is not null)
        {
            throw new ArgumentNullException(nameof(options), $"MaterialOptions2D.{missing} must not be null.");
        }

        MaterialParameter2D[] parameters = [.. options.Parameters!];
        MaterialTextureEntry[] textures = [.. options.Textures!];
        string? problem = NameProblem(options.Name!);
        if (problem is null)
        {
            ThrowIfUndefined(options);
            problem = (options.Kind == MaterialKind.Custom ? ShaderProblem(options, set) : BuiltInProblem(options, textures))
                ?? ParametersProblem(options.Kind, parameters)
                ?? TexturesProblem(textures);
        }

        return problem is null
            ? (options.Kind == MaterialKind.Custom ? parameters : WithDefaults(options.Kind, parameters), textures)
            : throw new ArgumentException($"MaterialOptions2D.{problem}", nameof(options));
    }

    private static string? NameProblem(string name) => name.Length is > 0 and <= MaxNameLength && !name.Any(char.IsControl)
        ? null
        : $"Name is '{Shader2D.Shown(name)}', but it must be 1 to 64 characters, none of them a control character.";

    private static void ThrowIfUndefined(MaterialOptions2D options)
    {
        (string Option, string Type, object Value)? undefined =
            options.Kind is < MaterialKind.Custom or > MaterialKind.SdfText ? (nameof(options.Kind), nameof(MaterialKind), options.Kind)
            : options.Blend is < MaterialBlend.PremultipliedAlpha or > MaterialBlend.Opaque ? (nameof(options.Blend), nameof(MaterialBlend), options.Blend)
            : options.Filter is not (Filter.Nearest or Filter.Linear) ? (nameof(options.Filter), nameof(Filter), options.Filter)
            : null;
        if (undefined is { } found)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), found.Value, $"MaterialOptions2D.{found.Option} must be a defined {found.Type}.");
        }
    }

    // For a custom material: its shader and the entry point.
    private static string? ShaderProblem(MaterialOptions2D options, MaterialSet2D set)
    {
        if (options.Shader is not { } shader)
        {
            return "Shader is missing, but a custom material needs one.";
        }

        if (shader.IsDisposed)
        {
            throw new ObjectDisposedException(
                typeof(Shader2D).FullName, $"MaterialOptions2D.Shader '{Shader2D.Shown(shader.Name)}' is disposed.");
        }

        return shader.Set != set
            ? $"Shader '{Shader2D.Shown(shader.Name)}' wasn't made by this material set."
            : options.EntryPoint.Length is 0 or > MaxNameLength
            ? Invariant($"EntryPoint has {options.EntryPoint.Length} characters, but a custom material needs 1 to 64.")
            : null;
    }

    // For a built-in kind: what only a custom material has.
    private static string? BuiltInProblem(MaterialOptions2D options, MaterialTextureEntry[] textures) =>
        options.Shader is not null ? "Shader is set, but only a custom material can have one."
        : options.EntryPoint.Length != 0 ? "EntryPoint is set, but only a custom material can have one."
        : textures.Length != 0 ? "Textures isn't empty, but only a custom material can have textures."
        : null;

    private static string? ParametersProblem(MaterialKind kind, MaterialParameter2D[] parameters)
    {
        if (parameters.Length > MaxParameters)
        {
            return Invariant($"Parameters has {parameters.Length} entries, but at most {MaxParameters} are allowed.");
        }

        string[] names = [.. parameters.Select(parameter => parameter.Name)];
        for (int i = 0; i < parameters.Length; i++)
        {
            _ = parameters[i].TryValidate(out string? problem);
            problem ??= MaterialRules.RepeatedNameProblem(MaterialRules.Parameter, i, names)
                ?? MaterialRules.BuiltInProblem(kind, i, parameters[i]);
            if (problem is not null)
            {
                // Only the sentences of TryValidate end with a full stop.
                return Invariant($"Parameters[{i}]: {problem.TrimEnd('.')}.");
            }
        }

        return null;
    }

    private static string? TexturesProblem(MaterialTextureEntry[] textures)
    {
        if (textures.Length > MaxTextures)
        {
            return Invariant($"Textures has {textures.Length} entries, but at most {MaxTextures} are allowed.");
        }

        string[] names = [.. textures.Select(texture => texture.Name)];
        for (int i = 0; i < textures.Length; i++)
        {
            if (names[i].Length == 0)
            {
                return Invariant($"Textures[{i}] has no name.");
            }

            if (MaterialRules.RepeatedNameProblem(MaterialRules.Texture, i, names) is { } repeated)
            {
                return Invariant($"Textures[{i}]: {repeated}.");
            }

            string? rule = textures[i].Path.Length != 0 ? "a path, but paths are only for material source files"
                : textures[i].Id.IsNone ? null
                : !textures[i].View.IsNull ? "an id and a view, but only one of them is allowed"
                : "an asset's id, but the material set has no asset database";
            if (rule is not null)
            {
                return Invariant($"Textures[{i}] '{Shader2D.Shown(names[i])}' has {rule}.");
            }
        }

        return null;
    }

    // Every parameter of a built-in kind, with the given values where there are any.
    private static MaterialParameter2D[] WithDefaults(MaterialKind kind, MaterialParameter2D[] given)
    {
        MaterialParameter2D[] all = [.. BuiltInParameters.Of(kind)];
        foreach (MaterialParameter2D parameter in given)
        {
            all[Array.FindIndex(all, declared => declared.Name == parameter.Name)] = parameter;
        }

        return all;
    }
}
