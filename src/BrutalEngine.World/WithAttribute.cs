using System;

namespace BrutalEngine.World;

/// <summary>
/// On the <c>Execute</c> method of an <see cref="EcsSystemAttribute"/> system: adds a <c>With</c> term to the generated
/// query. Requires <typeparamref name="T"/> without access to its data, as <see cref="QueryBuilder.With{T}"/>: for
/// tags, or a type the system doesn't touch.
/// </summary>
/// <typeparam name="T">The component type.</typeparam>
/// <remarks>
/// Declares no access and conflicts with nothing. Terms from these attributes follow the parameters' terms, in source
/// order; a combination that breaks a query rule throws from the generated <see cref="ISystem.Configure"/> as
/// <see cref="QueryBuilder"/> documents.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class WithAttribute<T> : Attribute
    where T : unmanaged, IComponent
{
}
