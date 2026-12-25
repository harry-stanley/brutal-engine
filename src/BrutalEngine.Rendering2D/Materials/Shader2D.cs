using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials.Internal;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// A shader for 2D materials, and what it contains: its entry points, the resources it binds and its push constants
/// (docs/design/rendering2d-materials.md, section 1).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="MaterialSet2D.CreateShader"/> makes shaders from cooked ones, for the materials of the same set. Its caller
/// owns the shader and disposes it; the set disposes those that are left with itself, and all of them when the graphics
/// device recovers from a loss.
/// </para>
/// <para>
/// A shader belongs to the thread that made it. Every member throws <see cref="WrongThreadException"/> on any other thread,
/// <see cref="Dispose"/> and <see cref="IsDisposed"/> included, and checks that first. After <see cref="Dispose"/> only
/// <see cref="Name"/>, <see cref="IsDisposed"/> and <see cref="Dispose"/> itself still work; the other members throw
/// <see cref="ObjectDisposedException"/>, whatever their argument is.
/// </para>
/// <para>
/// What a shader contains never changes. No member allocates, except when it throws.
/// </para>
/// </remarks>
public sealed class Shader2D : IDisposable
{
    // The most characters of a name that a message shows.
    private const int MaxShownChars = 64;

    private readonly ThreadAffinity _owner;
    private readonly string _name;
    private readonly ShaderEntryPoint2D[] _entryPoints;
    private readonly ShaderBinding2D[] _bindings;
    private readonly int _pushConstantSize;
    private readonly ShaderStages _pushConstantStages;
    private bool _disposed;

    /// <summary>Makes a shader that belongs to the calling thread.</summary>
    /// <param name="name">The name that messages give the shader.</param>
    /// <param name="entryPoints">The entry points. They are copied.</param>
    /// <param name="bindings">The bindings, ascending by set, then binding, each once. They are copied.</param>
    /// <param name="pushConstantSize">The size of the push constants in bytes, or 0 for none.</param>
    /// <param name="pushConstantStages">The stages that use the push constants.</param>
    /// <param name="set">The set that makes the shader, or <see langword="null"/> for none.</param>
    /// <param name="modules">The shader's GPU objects, which it holds from the start, or <see langword="null"/> for none.</param>
    /// <remarks>
    /// Only the name is checked: whoever reads a cooked shader has checked the rest. The order of the bindings is asserted,
    /// in a debug build.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    internal Shader2D(
        string name,
        ReadOnlySpan<ShaderEntryPoint2D> entryPoints,
        ReadOnlySpan<ShaderBinding2D> bindings,
        int pushConstantSize,
        ShaderStages pushConstantStages,
        MaterialSet2D? set = null,
        ShaderModules? modules = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        Debug.Assert(AreInOrder(bindings), "The bindings must ascend by set, then binding, each once.");
        _owner = ThreadAffinity.CurrentThread();
        _name = name;
        _entryPoints = entryPoints.ToArray();
        _bindings = bindings.ToArray();
        _pushConstantSize = pushConstantSize;
        _pushConstantStages = pushConstantStages;
        Modules = modules;
        Set = set;
        Node = new LinkedListNode<Shader2D>(this);
    }

    /// <summary>
    /// The set that made the shader, the only one whose materials can use it, or <see langword="null"/>. Checks nothing.
    /// </summary>
    internal MaterialSet2D? Set { get; }

    /// <summary>
    /// The shader's GPU objects, which its materials hold as well, or <see langword="null"/> for a shader that
    /// <see cref="MaterialSet2D.CreateShader"/> didn't make. Checks nothing.
    /// </summary>
    internal ShaderModules? Modules { get; }

    /// <summary>The shader's place in its set's list, which has it until the shader is disposed. Checks nothing.</summary>
    internal LinkedListNode<Shader2D> Node { get; }

    /// <summary>Gets the name that messages give the shader. It still answers after <see cref="Dispose"/>.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the shader.</exception>
    public string Name
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("Shader2D.Name");
            return _name;
        }
    }

    /// <summary>Gets the number of entry points.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the shader.</exception>
    /// <exception cref="ObjectDisposedException">The shader is disposed.</exception>
    public int EntryPointCount
    {
        get
        {
            ThrowIfUnusable("Shader2D.EntryPointCount");
            return _entryPoints.Length;
        }
    }

    /// <summary>Gets an entry point.</summary>
    /// <param name="index">The index, from 0 and below <see cref="EntryPointCount"/>.</param>
    /// <returns>The entry point at that index, in the order of the cooked shader.</returns>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the shader.</exception>
    /// <exception cref="ObjectDisposedException">The shader is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="EntryPointCount"/>.</exception>
    public ShaderEntryPoint2D GetEntryPoint(int index)
    {
        ThrowIfUnusable("Shader2D.GetEntryPoint");
        return Item(_entryPoints, index, nameof(EntryPointCount));
    }

    /// <summary>Gets the number of bindings.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the shader.</exception>
    /// <exception cref="ObjectDisposedException">The shader is disposed.</exception>
    public int BindingCount
    {
        get
        {
            ThrowIfUnusable("Shader2D.BindingCount");
            return _bindings.Length;
        }
    }

    /// <summary>Gets a binding.</summary>
    /// <param name="index">The index, from 0 and below <see cref="BindingCount"/>.</param>
    /// <returns>The binding at that index. They ascend by set, then binding.</returns>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the shader.</exception>
    /// <exception cref="ObjectDisposedException">The shader is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="BindingCount"/>.</exception>
    public ShaderBinding2D GetBinding(int index)
    {
        ThrowIfUnusable("Shader2D.GetBinding");
        return Item(_bindings, index, nameof(BindingCount));
    }

    /// <summary>Gets the size of the push constants in bytes.</summary>
    /// <value>0 for a shader without push constants.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the shader.</exception>
    /// <exception cref="ObjectDisposedException">The shader is disposed.</exception>
    public int PushConstantSize
    {
        get
        {
            ThrowIfUnusable("Shader2D.PushConstantSize");
            return _pushConstantSize;
        }
    }

    /// <summary>Gets the stages that use the push constants.</summary>
    /// <value><see cref="ShaderStages.None"/> for a shader without push constants.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the shader.</exception>
    /// <exception cref="ObjectDisposedException">The shader is disposed.</exception>
    public ShaderStages PushConstantStages
    {
        get
        {
            ThrowIfUnusable("Shader2D.PushConstantStages");
            return _pushConstantStages;
        }
    }

    /// <summary>Gets whether <see cref="Dispose"/> has been called.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the shader.</exception>
    public bool IsDisposed
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("Shader2D.IsDisposed");
            return _disposed;
        }
    }

    /// <summary>
    /// Ends the shader: no new material can use it. Those that use it already stay as they are. Calling it again does
    /// nothing.
    /// </summary>
    /// <remarks>
    /// The shader's GPU objects are destroyed with it, or with the last of its materials when that comes later. The graphics
    /// device keeps each object until the frames that may use it have completed. Works on a lost device, and after the
    /// device's own disposal.
    /// </remarks>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the shader.</exception>
    /// <exception cref="OutOfMemoryException">
    /// The device had no memory to keep an object for later. The shader is disposed, but its set still counts it: another
    /// call, or the set's <see cref="MaterialSet2D.Dispose"/>, destroys the rest.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("Shader2D.Dispose");
        _disposed = true;

        // In the set's list the shader still has its hold. If ending that throws, it stays there, and another call goes on.
        if (Node.List is { } shaders)
        {
            Modules?.Release();
            shaders.Remove(Node);
        }
    }

    /// <summary>Whether bindings ascend by set, then binding. The same binding twice doesn't.</summary>
    internal static bool AreInOrder(ReadOnlySpan<ShaderBinding2D> bindings)
    {
        for (int i = 1; i < bindings.Length; i++)
        {
            if ((bindings[i - 1].Set, bindings[i - 1].Binding).CompareTo((bindings[i].Set, bindings[i].Binding)) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// A shader's name as a message shows it: its first 64 characters, then <c>...</c> if there are more. Written as
    /// <c>\uXXXX</c> are control characters, line and paragraph separators, lone surrogates, and the characters that embed,
    /// override or isolate a text direction. So a long or crafted name can't flood a message or forge a log line. A
    /// surrogate pair that the cut would split is left out whole.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The text to show, without quotes around it. Allocates.</returns>
    internal static string Shown(string name)
    {
        int length = Math.Min(name.Length, MaxShownChars);
        if (length < name.Length && char.IsSurrogatePair(name[length - 1], name[length]))
        {
            length--;
        }

        StringBuilder shown = new(length + 3);
        ReadOnlySpan<char> rest = name.AsSpan(0, length);
        while (!rest.IsEmpty)
        {
            // Each of these is one UTF-16 unit, and so is what fails to decode: a lone surrogate.
            bool escaped = Rune.DecodeFromUtf16(rest, out Rune rune, out int used) != OperationStatus.Done
                || Rune.IsControl(rune) || rune.Value is (>= 0x2028 and <= 0x202E) or (>= 0x2066 and <= 0x2069);
            _ = escaped
                ? shown.Append(CultureInfo.InvariantCulture, $"\\u{(int)rest[0]:X4}")
                : shown.Append(rest[..used]);
            rest = rest[used..];
        }

        return length < name.Length ? shown.Append("...").ToString() : shown.ToString();
    }

    private T Item<T>(T[] table, int index, string count)
    {
        if ((uint)index >= (uint)table.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                index,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The index must be at least 0 and below {count}, which is {table.Length} for shader '{Shown(_name)}'."));
        }

        return table[index];
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
