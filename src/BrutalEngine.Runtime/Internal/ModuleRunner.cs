using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// Holds the registry's modules and starts and stops them with their failure policies (docs/design/runtime.md section 3).
/// </summary>
/// <remarks>Not thread-safe: the registry calls it on the main thread only. Load-time only: starting and adding allocate.</remarks>
internal sealed class ModuleRunner
{
    private readonly List<IEngineModule> _modules = [];
    private readonly List<ModuleInfo> _infos = [];
    private readonly List<ModuleState> _states = [];
    private readonly List<EngineError?> _errors = [];

    // The start order as indices into the lists above; null until Start has sorted the modules.
    private int[]? _order;

    /// <summary>Whether <see cref="Start"/> has run.</summary>
    public bool HasStarted => _order is not null;

    /// <summary>Whether a module with this name (ordinal) was added.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether one was added.</returns>
    public bool Contains(string name)
    {
        foreach (ModuleInfo info in _infos)
        {
            if (string.Equals(info.Name, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Adds a module in state <see cref="ModuleState.Registered"/>.</summary>
    /// <param name="module">The module.</param>
    /// <param name="info">The module's description, read once by the caller.</param>
    public void Add(IEngineModule module, ModuleInfo info)
    {
        _modules.Add(module);
        _infos.Add(info);
        _states.Add(ModuleState.Registered);
        _errors.Add(null);
    }

    /// <summary>Starts the modules in dependency order, applying each failure policy.</summary>
    /// <param name="context">The context handed to each module.</param>
    /// <param name="log">Where warnings and errors go.</param>
    /// <returns>
    /// Success, or the failure that stopped start-up, after the modules already started were stopped in reverse. The
    /// failure keeps the module's error kind and native code, and its message names the module.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Already started, or a dependency is unknown or circular (thrown by <see cref="ModuleOrder.Sort"/> before any start).
    /// </exception>
    /// <remarks>An exception from a module's start propagates unchanged; the modules started before it stay started.</remarks>
    public Result Start(EngineContext context, LogCategory log)
    {
        if (_order is not null)
        {
            throw new InvalidOperationException("The modules have already been started.");
        }

        ModuleInfo[] infos = [.. _infos];
        int[] order = ModuleOrder.Sort(infos);
        _order = order;
        foreach (int module in order)
        {
            // A module degraded by a dependency's failure is skipped.
            if (_states[module] != ModuleState.Registered)
            {
                continue;
            }

            Result started = _modules[module].Start(context);
            if (started.TryGetError(out EngineError error))
            {
                Result failure = infos[module].OnStartFailure == ModuleFailurePolicy.Fatal
                    ? Result.Failure(new EngineError(
                        error.Kind, $"Module '{infos[module].Name}' failed to start: {error.Message}", error.NativeCode))
                    : Degrade(infos, order, module, error, log);
                if (failure.IsFailure)
                {
                    Stop(context, log);
                    return failure;
                }

                continue;
            }

            _states[module] = ModuleState.Started;
        }

        return Result.Success;
    }

    /// <summary>Stops the started modules in reverse start order, logging exceptions.</summary>
    /// <param name="context">The context handed to each module.</param>
    /// <param name="log">Where errors go.</param>
    /// <remarks>
    /// Each module is marked <see cref="ModuleState.Stopped"/> whether its stop returns or throws, so it is never stopped
    /// twice. Does nothing before <see cref="Start"/>.
    /// </remarks>
    public void Stop(EngineContext context, LogCategory log)
    {
        int[] order = _order ?? [];
        for (int position = order.Length - 1; position >= 0; position--)
        {
            int module = order[position];
            if (_states[module] != ModuleState.Started)
            {
                continue;
            }

            try
            {
                _modules[module].Stop(context);
            }
#pragma warning disable CA1031 // A module's stop must not keep the next module from stopping (docs/design/runtime.md section 3): any exception is logged instead.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                log.Error($"Module '{_infos[module].Name}' threw while stopping; the next module still stops: {exception}");
            }

            _states[module] = ModuleState.Stopped;
        }
    }

    /// <summary>Returns the first started module, in start order, that is a <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The module type.</typeparam>
    /// <returns>The module, or <see langword="null"/>.</returns>
    public T? FindStarted<T>()
        where T : class
    {
        foreach (int module in _order ?? [])
        {
            if (_states[module] == ModuleState.Started && _modules[module] is T found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Returns the statuses: in registration order before <see cref="Start"/>, then in start order.</summary>
    /// <returns>A new array.</returns>
    public ModuleStatus[] Statuses()
    {
        var statuses = new ModuleStatus[_modules.Count];
        for (int position = 0; position < statuses.Length; position++)
        {
            int module = _order is null ? position : _order[position];
            statuses[position] = new ModuleStatus(_infos[module].Name, _states[module], _errors[module]);
        }

        return statuses;
    }

    // Marks a degradable module that failed to start, and every module that depends on it, degraded, with a warning each.
    // Returns a failure if a dependant is itself fatal: it can't run without the degraded module.
    private Result Degrade(ModuleInfo[] infos, int[] order, int failed, EngineError error, LogCategory log)
    {
        string name = infos[failed].Name;
        MarkDegraded(failed, error);
        log.Warning($"Module '{name}' failed to start and is degraded; the run continues without it: {error}");
        foreach (int dependant in ModuleOrder.Dependants(infos, order, failed))
        {
            string dependantName = infos[dependant].Name;
            if (infos[dependant].OnStartFailure == ModuleFailurePolicy.Fatal)
            {
                return Result.Failure(new EngineError(
                    ErrorKind.Unavailable, $"Module '{dependantName}' can't start: it depends on '{name}', which is degraded."));
            }

            MarkDegraded(dependant, error);
            log.Warning($"Module '{dependantName}' isn't started and is degraded: it depends on '{name}', which is degraded.");
        }

        return Result.Success;
    }

    private void MarkDegraded(int module, EngineError error)
    {
        _states[module] = ModuleState.Degraded;
        _errors[module] = error;
    }
}
