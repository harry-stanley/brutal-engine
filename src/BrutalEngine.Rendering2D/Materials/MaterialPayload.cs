using System;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Rendering2D.Materials.Internal;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// Cooked 2D materials, the payload of the asset kind <c>MATL</c> (docs/design/rendering2d-materials.md, section 4).
/// </summary>
/// <remarks>Any thread may call every member, also at the same time.</remarks>
internal static class MaterialPayload
{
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
