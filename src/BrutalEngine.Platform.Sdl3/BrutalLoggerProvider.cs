using System;
using System.Collections.Generic;
using System.Threading;
using BrutalEngine.Core.Logging;
using Microsoft.Extensions.Logging;
using EngineLogLevel = BrutalEngine.Core.Logging.LogLevel;
using MelLogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace BrutalEngine.Platform.Sdl3;

/// <summary>
/// The <see cref="ILoggerProvider"/> behind the BRUTAL log bridge: its loggers forward what BRUTAL's modules log into
/// the engine <see cref="BrutalEngine.Core.Logging.Logger"/> it targets, under category <c>Brutal.&lt;BRUTAL category&gt;</c>
/// (docs/design/platform.md section 10).
/// </summary>
/// <remarks>
/// <para>
/// Levels map one to one (<see cref="MelLogLevel.Debug"/> to <see cref="EngineLogLevel.Debug"/> through
/// <see cref="MelLogLevel.Critical"/> to <see cref="EngineLogLevel.Critical"/>). <see cref="MelLogLevel.Trace"/>,
/// <see cref="MelLogLevel.None"/> and undefined levels are never enabled and never forwarded, whatever the target's
/// levels: BRUTAL logs a trace on every native call. A level is enabled only while a target is set and its category is
/// enabled at that level, so BRUTAL doesn't format messages the engine would drop.
/// </para>
/// <para>
/// One provider serves the whole process (BRUTAL's <c>LogSystem</c> creates its loggers once): <see cref="SetTarget"/>
/// re-points every logger it created, and loggers it creates later bind to the current target. A forwarded message is
/// the text BRUTAL formatted, followed by a new line and the exception's text when one is passed; it is logged with no
/// caller file. Scopes and structured properties aren't forwarded.
/// </para>
/// <para>
/// Thread-safe: BRUTAL may log from any thread. Forwarding allocates (the formatted text); a disabled level allocates
/// nothing.
/// </para>
/// </remarks>
internal sealed class BrutalLoggerProvider : ILoggerProvider
{
    /// <summary>The prefix of every engine category the provider logs to.</summary>
    internal const string CategoryPrefix = "Brutal.";

    // Logger's own limit on category names (BrutalEngine.Core.Logging.Logger.CreateCategory).
    private const int MaxCategoryNameLength = 64;

    private readonly Lock _lock = new();
    private readonly List<ForwardingLogger> _loggers = [];
    private Logger? _target;

    /// <summary>Creates a logger that forwards BRUTAL category <paramref name="categoryName"/>.</summary>
    /// <param name="categoryName">The BRUTAL category name.</param>
    /// <returns>The logger, bound to the current target, if any.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="categoryName"/> is <see langword="null"/>.</exception>
    public ILogger CreateLogger(string categoryName)
    {
        ArgumentNullException.ThrowIfNull(categoryName);
        var logger = new ForwardingLogger(EngineCategoryName(categoryName));
        lock (_lock)
        {
            logger.Bind(_target);
            _loggers.Add(logger);
        }

        return logger;
    }

    /// <summary>Points every logger of this provider at <paramref name="target"/>, or unbinds them all.</summary>
    /// <param name="target">
    /// The engine logger to forward to, or <see langword="null"/> to forward nothing. A logger that can't create a
    /// category (it is disposed or already holds its maximum) forwards nothing to it.
    /// </param>
    /// <remarks>Takes effect for log calls that start after it returns. Allocates.</remarks>
    public void SetTarget(Logger? target)
    {
        lock (_lock)
        {
            _target = target;
            foreach (ForwardingLogger logger in _loggers)
            {
                logger.Bind(target);
            }
        }
    }

    /// <summary>Does nothing: the provider outlives BRUTAL's logger factory, which is never disposed.</summary>
    public void Dispose()
    {
    }

    /// <summary>The engine category for a BRUTAL category name.</summary>
    /// <param name="brutalCategory">The BRUTAL category name.</param>
    /// <returns>
    /// <see cref="CategoryPrefix"/> followed by the name, cut to the engine's 64-character limit, with each character
    /// the engine doesn't allow in a category name replaced by <c>_</c>.
    /// </returns>
    internal static string EngineCategoryName(string brutalCategory)
    {
        int length = CategoryPrefix.Length + Math.Min(brutalCategory.Length, MaxCategoryNameLength - CategoryPrefix.Length);
        return string.Create(length, brutalCategory, static (name, source) =>
        {
            CategoryPrefix.CopyTo(name);
            for (int i = CategoryPrefix.Length; i < name.Length; i++)
            {
                char c = source[i - CategoryPrefix.Length];
                name[i] = char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_';
            }
        });
    }

    // Trace (BRUTAL's per-call traces), None and undefined levels map to None, which no category enables.
    private static EngineLogLevel Map(MelLogLevel level) => level switch
    {
        MelLogLevel.Debug => EngineLogLevel.Debug,
        MelLogLevel.Information => EngineLogLevel.Information,
        MelLogLevel.Warning => EngineLogLevel.Warning,
        MelLogLevel.Error => EngineLogLevel.Error,
        MelLogLevel.Critical => EngineLogLevel.Critical,
        _ => EngineLogLevel.None,
    };

    // Forwards one BRUTAL category to its engine category in the current target.
    private sealed class ForwardingLogger(string engineCategory) : ILogger
    {
        // The engine category in the current target, or null when unbound. Boxed, so a reader on another thread sees
        // the whole value; replaced (never mutated) under the provider's lock.
        private volatile Binding? _binding;

        public void Bind(Logger? target) => _binding = target is null ? null : TryCreate(target, engineCategory);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(MelLogLevel logLevel) => _binding is { } binding && binding.Category.IsEnabled(Map(logLevel));

        public void Log<TState>(MelLogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            EngineLogLevel level = Map(logLevel);
            if (_binding is not { } binding || !binding.Category.IsEnabled(level))
            {
                return;
            }

            string message = formatter(state, exception);
            if (exception is not null)
            {
                message = message + Environment.NewLine + exception;
            }

            binding.Category.Log(level, $"{message}", callerFile: string.Empty, callerLine: 0);
        }

        private static Binding? TryCreate(Logger target, string name)
        {
            try
            {
                return new Binding(target.CreateCategory(name));
            }
            catch (InvalidOperationException)
            {
                // The target is full or disposed (ObjectDisposedException derives from InvalidOperationException):
                // this category forwards nothing rather than throw into BRUTAL, which may be logging from a callback.
                return null;
            }
        }
    }

    private sealed record Binding(LogCategory Category);
}
