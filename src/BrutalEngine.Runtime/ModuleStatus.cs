using BrutalEngine.Core;

namespace BrutalEngine.Runtime;

/// <summary>A module's name, where it is in its life and the error that degraded it, if any (docs/design/runtime.md section 3).</summary>
/// <param name="Name">The module's <see cref="ModuleInfo.Name"/>.</param>
/// <param name="State">Where the module is in its life.</param>
/// <param name="Error">The error that degraded the module, or <see langword="null"/> when there is none.</param>
/// <remarks>
/// <para>
/// The module registry reports one per module, in start order once the modules have started. The values are stored as
/// given, without validation; <c>default(ModuleStatus)</c> has a <see langword="null"/> <see cref="Name"/>. Equality
/// compares the name (ordinal), the state and the error.
/// </para>
/// <para>
/// Plain immutable data: safe to share between threads. Creating, copying and comparing one allocates nothing;
/// <see cref="object.ToString"/> is the compiler-generated record form, which allocates and formats numbers with the
/// current culture.
/// </para>
/// </remarks>
public readonly record struct ModuleStatus(string Name, ModuleState State, EngineError? Error);
