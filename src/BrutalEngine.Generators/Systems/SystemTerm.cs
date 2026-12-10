namespace BrutalEngine.Generators.Systems;

/// <summary>One parameter of a system's <c>Execute</c>, or one term attribute on it, as strings only.</summary>
/// <param name="Kind">
/// <see cref="Context"/> or <see cref="Entity"/> for those parameters; otherwise the <c>QueryBuilder</c> method the
/// term becomes: <c>Read</c> or <c>Write</c> for a component parameter, <c>With</c>, <c>Without</c>, <c>Changed</c> or
/// <c>Added</c> for an attribute.
/// </param>
/// <param name="Type">The component type as fully qualified C# source; empty for the context and the entity.</param>
internal sealed record SystemTerm(string Kind, string Type)
{
    /// <summary>The kind of the <c>in SystemContext</c> parameter.</summary>
    public const string Context = "Context";

    /// <summary>The kind of the <c>Entity</c> parameter.</summary>
    public const string Entity = "Entity";

    /// <summary>The kind of a <c>ref</c> component parameter.</summary>
    public const string Write = "Write";

    /// <summary>The kind of an <c>in</c> component parameter.</summary>
    public const string Read = "Read";
}
