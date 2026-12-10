using System.Collections.Generic;
using BrutalEngine.World;

namespace BrutalEngine.Generators.Tests.Systems;

// The component types and probes the generated systems use. They implement IComponent by hand and are public, so the
// compiled system snippets (SystemSnippet) reference this assembly and share these types with the tests.
/// <summary>The info a hand-written component gives for its full name.</summary>
public static class TestComponentInfo
{
    public static ComponentInfo For(string fullName, bool isTag = false) => new()
    {
        StableId = StableComponentId.FromFullName(fullName),
        SchemaVersion = 1,
        FullName = fullName,
        IsTag = isTag,
    };
}

public struct Position(float x, float y) : IComponent
{
    public float X { get; set; } = x;

    public float Y { get; set; } = y;

    static ComponentInfo IComponent.Info => TestComponentInfo.For(typeof(Position).FullName!);
}

public struct Velocity(float x, float y) : IComponent
{
    public float X { get; set; } = x;

    public float Y { get; set; } = y;

    static ComponentInfo IComponent.Info => TestComponentInfo.For(typeof(Velocity).FullName!);
}

public struct Health(int value) : IComponent
{
    public int Value { get; set; } = value;

    static ComponentInfo IComponent.Info => TestComponentInfo.For(typeof(Health).FullName!);
}

public struct Marker : IComponent
{
    static ComponentInfo IComponent.Info => TestComponentInfo.For(typeof(Marker).FullName!, isTag: true);
}

public struct Frozen : IComponent
{
    static ComponentInfo IComponent.Info => TestComponentInfo.For(typeof(Frozen).FullName!, isTag: true);
}

/// <summary>One of eight distinct one-int components for the eight-parameter system; <typeparamref name="TSlot"/> tells them apart.</summary>
public struct Slot<TSlot>(int value) : IComponent
    where TSlot : struct
{
    public int Value { get; set; } = value;

    static ComponentInfo IComponent.Info => TestComponentInfo.For(typeof(Slot<TSlot>).FullName!);
}

// The type arguments that make Slot<T> eight distinct components.
public struct S1;

public struct S2;

public struct S3;

public struct S4;

public struct S5;

public struct S6;

public struct S7;

public struct S8;

/// <summary>What a recording system saw, one entry per <c>Execute</c> call.</summary>
public sealed class VisitLog
{
    public List<Entity> Entities { get; } = [];

    public List<int> Values { get; } = [];

    public List<SystemContext> Contexts { get; } = [];

    public void Visit(Entity entity) => Entities.Add(entity);

    public void Visit(in SystemContext context, Entity entity, int value)
    {
        Contexts.Add(context);
        Entities.Add(entity);
        Values.Add(value);
    }
}

/// <summary>A generated system that logs each <c>Execute</c> call.</summary>
public interface IRecordingSystem
{
    public VisitLog Log { get; }
}

/// <summary>A generated system that folds what it visits into a sum, allocating nothing.</summary>
public interface ISumSystem
{
    public long Sum { get; }
}
