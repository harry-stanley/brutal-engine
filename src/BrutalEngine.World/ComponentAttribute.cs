using System;

namespace BrutalEngine.World;

/// <summary>
/// Marks a <c>partial struct</c> as a component: the component generator, which ships in this package, implements
/// <see cref="IComponent"/> on it, with <see cref="IComponent.Info"/> built from compile-time constants.
/// </summary>
/// <remarks>
/// <para>
/// The generated <see cref="ComponentInfo"/> has <see cref="ComponentInfo.StableId"/> equal to
/// <see cref="StableComponentId.FromFullName"/> of the type's full metadata name (computed at compile time),
/// <see cref="ComponentInfo.SchemaVersion"/> equal to <see cref="SchemaVersion"/>, and <see cref="ComponentInfo.IsTag"/>
/// set when the struct declares no instance fields, auto-properties or primary-constructor parameters. Reading it
/// allocates nothing and uses no reflection, so it works under NativeAOT.
/// </para>
/// <para>
/// The generator emits code only for a <c>partial struct</c> that isn't generic, whose containing types (if any) are
/// all partial and none generic. It reports nothing for other shapes yet: they simply don't implement
/// <see cref="IComponent"/>.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class ComponentAttribute : Attribute
{
    /// <summary>
    /// The version of the struct's data layout, copied into <see cref="ComponentInfo.SchemaVersion"/>. Default <c>1</c>;
    /// raise it when the layout changes. The registry rejects <c>0</c> when the type is registered.
    /// </summary>
    public uint SchemaVersion { get; set; } = 1;
}
