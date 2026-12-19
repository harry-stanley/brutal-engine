using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace BrutalEngine.Audio.Tests.Backend;

/// <summary>
/// Writes members as C# declares them, with full type names and the nullability of every reference type ('!' not null,
/// '?' nullable, '~' oblivious), as the PublicAPI files write them, so tests can compare them with literal tables.
/// </summary>
internal static class Signatures
{
    /// <summary>Every member <paramref name="type"/> declares, one line each, in ordinal order.</summary>
    public static string[] DeclaredMembers(Type type)
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;
        NullabilityInfoContext nullability = new();
        IEnumerable<string> properties = type.GetProperties(Declared).Select(p =>
            $"{Describe(nullability.Create(p))} {p.Name} {{ {Accessors(p)} }}");
        IEnumerable<string> methods = type.GetMethods(Declared).Where(m => !m.IsSpecialName).Select(m =>
            $"{Describe(nullability.Create(m.ReturnParameter))} {m.Name}({Parameters(m, nullability)})");
        IEnumerable<string> others = type.GetEvents(Declared).Select(e => $"event {e.Name}")
            .Concat(type.GetFields(Declared).Select(f => $"field {f.Name}"))
            .Concat(type.GetNestedTypes(Declared).Select(t => $"nested {t.Name}"));
        return [.. properties.Concat(methods).Concat(others).Order(StringComparer.Ordinal)];
    }

    /// <summary>A method's or constructor's parameter list, with <c>in</c>, <c>ref</c> and <c>out</c> modifiers.</summary>
    public static string Parameters(MethodBase method, NullabilityInfoContext nullability) =>
        string.Join(", ", method.GetParameters().Select(p => $"{Modifier(p)}{Describe(nullability.Create(p))} {p.Name}"));

    private static string Accessors(PropertyInfo property)
    {
        string get = property.GetMethod is { IsPublic: true } ? "get;" : string.Empty;
        string set = property.SetMethod switch
        {
            null => string.Empty,
            { IsPublic: false } => " (non-public setter)",
            MethodInfo setter when setter.ReturnParameter.GetRequiredCustomModifiers()
                .Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)) => " init;",
            _ => " set;",
        };
        return get + set;
    }

    private static string Modifier(ParameterInfo parameter)
    {
        if (!parameter.ParameterType.IsByRef)
        {
            return string.Empty;
        }

        return parameter.IsOut ? "out " : parameter.IsIn ? "in " : "ref ";
    }

    private static string Describe(NullabilityInfo info)
    {
        Type type = info.Type.IsByRef ? info.Type.GetElementType()! : info.Type;
        if (Nullable.GetUnderlyingType(type) is Type underlying)
        {
            return underlying.FullName + "?";
        }

        string name = type.IsGenericType
            ? $"{type.Namespace}.{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", info.GenericTypeArguments.Select(Describe))}>"
            : type.FullName!;
        string state = info.ReadState switch
        {
            NullabilityState.NotNull => "!",
            NullabilityState.Nullable => "?",
            _ => "~",
        };
        return type.IsValueType ? name : name + state;
    }
}
