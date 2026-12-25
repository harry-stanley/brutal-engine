using System;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Rendering2D.Materials.Internal;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// Cooked 2D materials, the payload of the asset kind <c>MATL</c> (docs/design/rendering2d-materials.md, section 4).
/// </summary>
/// <remarks>Any thread may call every member, also at the same time. Nothing loads cooked materials yet.</remarks>
public static class MaterialPayload
{
    /// <summary>Writes a material's payload, for a tool that cooks materials.</summary>
    /// <param name="content">What the payload holds. It isn't kept.</param>
    /// <returns>
    /// The whole payload, version 1, in a new array. Its bytes depend on the content alone: the names stand in it without
    /// gaps, the entry point's first, then the parameters' and the textures' in their order, and every reserved byte is 0. A
    /// component that a parameter's type doesn't use is written as 0, also where the content has -0; any other -0 is kept.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The content breaks a rule, so that the engine wouldn't read its payload. The message names the first broken one: the
    /// field, for a parameter or a texture with its place in the list, counted from 0 (<c>Parameter2</c>), and what is
    /// allowed. It quotes no path, and no name except those of a built-in kind's parameters. The rules, in order:
    /// <list type="number">
    /// <item>The entry point's name and the two lists aren't <see langword="null"/>.</item>
    /// <item>
    /// The kind and the blend are defined values, and so is the filter, which is linear for a built-in kind. There are at
    /// most 16 parameters and 4 textures, and no texture for a built-in kind.
    /// </item>
    /// <item>
    /// A custom material has a shader and an entry point's name of 1 to 64 ASCII letters, digits and underscores that doesn't
    /// start with a digit. A built-in kind has neither.
    /// </item>
    /// <item>
    /// Each parameter has a name of 1 to 64 ASCII letters, digits and underscores that no earlier parameter has, and a type,
    /// a range and a value as <see cref="MaterialParameter2D"/> describes them. For a built-in kind it is one of that kind's
    /// parameters, with its type and range.
    /// </item>
    /// <item>
    /// Each texture has a name, as a parameter has, that no earlier texture has; no path and no view; and an id that no
    /// earlier texture has.
    /// </item>
    /// </list>
    /// </exception>
    /// <remarks>
    /// The shader and the textures have to be among the dependencies of the asset that gets the payload. Only the caller
    /// knows those, so this isn't checked. Each list of the content is read once, and an exception that it throws is passed
    /// on. Allocates the payload and some working memory.
    /// </remarks>
    public static byte[] Write(MaterialPayloadContent content) => MaterialPayloadWriter.Write(content);

    /// <summary>Checks a whole payload and reads it.</summary>
    /// <param name="payload">The whole payload.</param>
    /// <param name="dependencies">The ids that the asset lists as its dependencies.</param>
    /// <returns>
    /// The material, or the first failed check's error. The header's checks come first (<see cref="MaterialHeader.Read"/>).
    /// Those after it are all <see cref="ErrorKind.InvalidData"/>, and their message names the entry with its place in the
    /// list, counted from 0 (<c>Parameter2</c>), the field, its value and what is allowed:
    /// <list type="number">
    /// <item>
    /// For each parameter: its name has 1 to 64 bytes inside the strings, only ASCII letters, digits and underscores, and no
    /// earlier parameter has it; its type is defined; its reserved field is 0; its range and value keep the rules of
    /// <see cref="MaterialParameter2D"/>; and for a built-in kind, it is one of that kind's parameters, with its type and
    /// range.
    /// </item>
    /// <item>
    /// For each texture: its name, as for a parameter, among the textures; its reserved bytes are 0; its id is set, no
    /// earlier texture has it, and it is a dependency.
    /// </item>
    /// <item>The shader of a custom material is a dependency.</item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// <para>
    /// Names may stand anywhere in the strings: bytes that no name uses aren't checked, and names may share theirs. A
    /// component that the parameter's type doesn't use is 0 in the result, also where the payload has -0.
    /// </para>
    /// <para>
    /// The lists of the result can't be changed, not by a cast either. No message quotes text from the payload, only numbers
    /// and ids. Allocates the result, or the message.
    /// </para>
    /// </remarks>
    internal static Result<MaterialPayloadContent> Read(ReadOnlySpan<byte> payload, ReadOnlySpan<AssetId> dependencies) =>
        MaterialPayloadReader.Read(payload, dependencies);
}
