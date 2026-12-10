using System;

namespace BrutalEngine.World;

/// <summary>
/// On the <c>Execute</c> method of an <see cref="EcsSystemAttribute"/> system: adds a <c>Changed</c> term to the
/// generated query. Requires <typeparamref name="T"/> and visits only chunks whose <c>Changed</c> tick for it is newer
/// than the system's last run, as <see cref="QueryBuilder.Changed{T}"/>.
/// </summary>
/// <typeparam name="T">The component type.</typeparam>
/// <remarks>
/// Declares read access. Combines with a <c>ref</c> or <c>in</c> parameter of the same type; on a tag,
/// <see cref="ISystem.Configure"/> throws (<see cref="QueryBuilder.Build"/>). Terms from these attributes follow the
/// parameters' terms, in source order; a combination that breaks a query rule throws from the generated
/// <see cref="ISystem.Configure"/> as <see cref="QueryBuilder"/> documents.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class ChangedAttribute<T> : Attribute
    where T : unmanaged, IComponent
{
}
