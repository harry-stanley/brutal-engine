using System;

namespace BrutalEngine.World;

/// <summary>
/// Marks a <c>sealed partial class</c> with one <c>Execute</c> method as a system: the system generator, which ships in
/// this package, implements <see cref="ISystem"/> on it with a query and a chunk loop that calls <c>Execute</c> once per
/// matching entity (docs/design/world.md section 9).
/// </summary>
/// <remarks>
/// <para>
/// <b>Execute.</b> An optional leading <c>in <see cref="SystemContext"/></c>, an optional <see cref="Entity"/> (by value),
/// then 1 to 8 components: a <c>ref</c> component declares <c>Write</c>, an <c>in</c> component declares <c>Read</c>. The
/// method may be private; it returns <see langword="void"/> and isn't generic. <see cref="WithAttribute{T}"/>,
/// <see cref="WithoutAttribute{T}"/>, <see cref="ChangedAttribute{T}"/> and <see cref="AddedAttribute{T}"/> on the method
/// add those terms after the parameters' terms, in source order.
/// </para>
/// <para>
/// <b>What is generated.</b> <see cref="ISystem.Configure"/> builds the system's query from those terms, so the system's
/// access is exactly what they declare, then calls the optional user method <c>partial void OnConfigure(SystemBuilder
/// builder)</c> for extra <see cref="SystemBuilder.Reads{T}"/> or <see cref="SystemBuilder.Writes{T}"/>.
/// <see cref="ISystem.Run"/> enumerates the query's chunks, takes each component's span once per chunk
/// (<see cref="ChunkView.Write{T}"/> stamps the column's change tick) and calls <c>Execute</c> for every row: the same
/// loop as a hand-written chunk loop, with no allocation and no reflection, so it works under NativeAOT. The query is
/// kept in a private field named <c>_query</c>.
/// </para>
/// <para>
/// <b>Shapes.</b> The class may be nested in partial types and may be generic. Anything else (not a
/// <c>sealed partial class</c>, no <c>Execute</c> or several, a parameter outside the shape above) gets no
/// implementation yet, so the class doesn't implement <see cref="ISystem"/>.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class EcsSystemAttribute : Attribute
{
}
