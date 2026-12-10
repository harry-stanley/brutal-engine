using System;
using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using BrutalEngine.Generators.Systems;
using BrutalEngine.World;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace BrutalEngine.Generators.Tests.Systems;

/// <summary>
/// The <c>[EcsSystem]</c> classes the runtime tests run: compiled once with the system generator against this assembly's
/// components, loaded into a load context of their own, and created fresh per test.
/// </summary>
internal static class SystemSnippet
{
    public const string Source = """
        using BrutalEngine.Generators.Tests.Systems;
        using BrutalEngine.World;

        namespace Probe
        {
            [EcsSystem]
            public sealed partial class VisitSystem : IRecordingSystem
            {
                public VisitLog Log { get; } = new();

                [With<Marker>]
                [Without<Frozen>]
                private void Execute(Entity entity, ref Position position, in Velocity velocity)
                {
                    Log.Visit(entity);
                    position.X += velocity.X;
                    position.Y += velocity.Y;
                }
            }

            [EcsSystem]
            public sealed partial class ReadVelocitySystem : IRecordingSystem
            {
                public VisitLog Log { get; } = new();

                private void Execute(Entity entity, in Velocity velocity) => Log.Visit(entity);
            }

            [EcsSystem]
            public sealed partial class ContextSystem : IRecordingSystem
            {
                public VisitLog Log { get; } = new();

                private void Execute(in SystemContext context, Entity entity, in Health health) => Log.Visit(in context, entity, health.Value);
            }

            [EcsSystem]
            public sealed partial class ChangedSystem : IRecordingSystem
            {
                public VisitLog Log { get; } = new();

                [Changed<Position>]
                private void Execute(Entity entity, in Health health) => Log.Visit(entity);
            }

            [EcsSystem]
            public sealed partial class AddedSystem : IRecordingSystem
            {
                public VisitLog Log { get; } = new();

                [Added<Velocity>]
                private void Execute(Entity entity, in Health health) => Log.Visit(entity);
            }

            // Declares its random access in the user's OnConfigure: a write of Health, and of the two tags VisitSystem
            // names only in With and Without.
            [EcsSystem]
            public sealed partial class OnConfigureSystem
            {
                private void Execute(in Velocity velocity)
                {
                }

                partial void OnConfigure(SystemBuilder builder) => builder.Writes<Health>().Writes<Marker>().Writes<Frozen>();
            }

            [EcsSystem]
            public sealed partial class MoveSystem
            {
                [Without<Frozen>]
                private void Execute(in SystemContext context, ref Position position, in Velocity velocity)
                {
                    position.X += velocity.X * context.DeltaSeconds;
                    position.Y += velocity.Y * context.DeltaSeconds;
                }
            }

            [EcsSystem]
            public sealed partial class SumSystem : ISumSystem
            {
                public long Sum { get; private set; }

                [Changed<Position>]
                private void Execute(Entity entity, in Health health) => Sum += entity.Index + health.Value;
            }

            // Every write takes a different multiple of the read after it, so a column passed in the wrong place shows.
            [EcsSystem]
            public sealed partial class EightSystem
            {
                private static void Execute(
                    ref Slot<S1> c1, in Slot<S2> c2, ref Slot<S3> c3, in Slot<S4> c4, ref Slot<S5> c5, in Slot<S6> c6, ref Slot<S7> c7, in Slot<S8> c8)
                {
                    c1.Value += c2.Value;
                    c3.Value += 3 * c4.Value;
                    c5.Value += 5 * c6.Value;
                    c7.Value += 7 * c8.Value;
                }
            }
        }

        namespace Probe.Access
        {
            public partial class Outer
            {
                [EcsSystem]
                internal sealed partial class AllTermsSystem
                {
                    [With<Marker>]
                    [Without<Frozen>]
                    [Changed<Position>]
                    [Added<Velocity>]
                    private void Execute(in SystemContext context, Entity entity, ref Position position, in Velocity velocity) => position.X += velocity.X;
                }
            }
        }
        """;

    private static readonly Lazy<Assembly> _assembly = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The references the snippet compiles against: the harness's, plus this assembly for its components.</summary>
    public static ImmutableArray<MetadataReference> References =>
        [.. GeneratorHarness.References(), MetadataReference.CreateFromFile(typeof(SystemSnippet).Assembly.Location)];

    /// <summary>
    /// A new instance of the snippet's system <paramref name="name"/> (in namespace <c>Probe</c>), added to
    /// <paramref name="schedule"/> under its own name. Without the generator the class doesn't implement
    /// <see cref="ISystem"/>, and the cast throws.
    /// </summary>
    public static object Add(Schedule schedule, string name)
    {
        object system = Activator.CreateInstance(_assembly.Value.GetType("Probe." + name, throwOnError: true)!)!;
        schedule.Add((ISystem)system, new SystemOptions { Name = name });
        return system;
    }

    private static Assembly Load()
    {
        (Compilation output, _) = GeneratorHarness.Run(
            new SystemGenerator().AsSourceGenerator(), GeneratorHarness.Compile(References, Source), CancellationToken.None);
        using MemoryStream image = new();
        EmitResult emitted = output.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", GeneratorHarness.Problems(emitted.Diagnostics)));
        image.Position = 0;

        // Not collectible: the systems' types stay loaded for the test run. BrutalEngine.World and this assembly resolve
        // from the default context, so the systems use the tests' own component types.
        return new AssemblyLoadContext("SystemSnippet").LoadFromStream(image);
    }
}
