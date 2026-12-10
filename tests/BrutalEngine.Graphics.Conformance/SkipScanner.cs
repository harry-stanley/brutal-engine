using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Xunit.v3;

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// Finds every way a test can be skipped or left out of a run, by reading test metadata and method bodies: the suite's
/// "no skipping on capabilities" rule (docs/design/graphics.md section 15), checked without an analyzer.
/// </summary>
/// <remarks>
/// <para>
/// Metadata: an <see cref="IFactAttribute"/> (facts and theories) with <c>Skip</c>, <c>SkipExceptions</c> or
/// <c>Explicit</c> set, and an <see cref="IDataAttribute"/> (a theory's data rows) with <c>Skip</c> or <c>Explicit</c>
/// set. <c>SkipUnless</c> and <c>SkipWhen</c> act only together with <c>Skip</c>, which xUnit requires beside them.
/// </para>
/// <para>
/// Bodies, of every method and constructor of every type given, compiler-generated ones (lambdas, iterators, async
/// state machines) included: a call to a member of an <c>Xunit</c> namespace that skips at run time
/// (<c>Assert.Skip</c>, <c>SkipUnless</c>, <c>SkipWhen</c>, <c>SkipException.ForSkip</c>, a <c>SkipException</c>
/// constructor) or sets a theory data row's <c>Skip</c> or <c>Explicit</c>. The
/// IL is walked opcode by opcode, so an operand's bytes are never read as a call.
/// </para>
/// </remarks>
internal static class SkipScanner
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly string[] _skipMembers = ["Skip", "SkipUnless", "SkipWhen", "ForSkip", "set_Skip", "set_Explicit"];

    /// <summary>Scans the types and returns one line per skip found, naming the type, the member and the form.</summary>
    /// <param name="types">The types to scan; nested types are scanned only when listed.</param>
    /// <returns>The findings; empty when nothing skips.</returns>
    public static List<string> Scan(IEnumerable<Type> types)
    {
        Dictionary<short, OpCode> opCodes = OpCodesByValue();
        var findings = new List<string>();
        foreach (Type type in types)
        {
            foreach (MethodBase method in Members(type))
            {
                string where = $"{type.FullName}.{method.Name}";
                ScanMetadata(method, where, findings);
                ScanBody(method, where, opCodes, findings);
            }
        }

        return findings;
    }

    private static IEnumerable<MethodBase> Members(Type type)
    {
        foreach (MethodInfo method in type.GetMethods(Declared))
        {
            yield return method;
        }

        foreach (ConstructorInfo constructor in type.GetConstructors(Declared))
        {
            yield return constructor;
        }
    }

    private static void ScanMetadata(MethodBase method, string where, List<string> findings)
    {
        foreach (object attribute in method.GetCustomAttributes(inherit: true))
        {
            if (attribute is IFactAttribute fact && (fact.Skip is not null || fact.SkipExceptions is { Length: > 0 } || fact.Explicit))
            {
                findings.Add($"{where}: [{attribute.GetType().Name}] skips or is explicit");
            }

            if (attribute is IDataAttribute data && (data.Skip is not null || data.Explicit is true))
            {
                findings.Add($"{where}: a data row [{attribute.GetType().Name}] skips or is explicit");
            }
        }
    }

    private static void ScanBody(MethodBase method, string where, Dictionary<short, OpCode> opCodes, List<string> findings)
    {
        byte[]? il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            return;
        }

        int offset = 0;
        while (offset < il.Length)
        {
            short value = il[offset] == 0xFE ? (short)(0xFE00 | il[offset + 1]) : il[offset];
            OpCode opCode = opCodes[value];
            offset += opCode.Size;
            if (opCode.OperandType == OperandType.InlineMethod)
            {
                MethodBase? callee = Resolve(method, BitConverter.ToInt32(il, offset));
                if (callee is not null && IsSkip(callee))
                {
                    findings.Add($"{where}: calls {callee.DeclaringType?.Name}.{callee.Name}");
                }
            }

            offset += OperandSize(opCode, il, offset);
        }
    }

    private static MethodBase? Resolve(MethodBase method, int token)
    {
        Type[]? typeArguments = method.DeclaringType is { IsGenericType: true } owner ? owner.GetGenericArguments() : null;
        Type[]? methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        return method.Module.ResolveMethod(token, typeArguments, methodArguments);
    }

    private static bool IsSkip(MethodBase callee)
    {
        Type? owner = callee.DeclaringType;
        if (owner?.Namespace is not { } ns || !(ns == "Xunit" || ns.StartsWith("Xunit.", StringComparison.Ordinal)))
        {
            return false;
        }

        return (callee.IsConstructor && owner.Name == "SkipException") || Array.IndexOf(_skipMembers, callee.Name) >= 0;
    }

    private static int OperandSize(OpCode opCode, byte[] il, int offset) => opCode.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, offset)),
        _ => 4,
    };

    private static Dictionary<short, OpCode> OpCodesByValue()
    {
        var opCodes = new Dictionary<short, OpCode>();
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var opCode = (OpCode)field.GetValue(null)!;
            opCodes[opCode.Value] = opCode;
        }

        return opCodes;
    }
}
