using System;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>What a <see cref="TestSystem"/> does when it runs.</summary>
/// <param name="context">The context the schedule hands the system.</param>
internal delegate void RunAction(in SystemContext context);

/// <summary>
/// A system whose <see cref="ISystem.Configure"/> and <see cref="ISystem.Run"/> run given actions and count their calls.
/// </summary>
/// <param name="configure">What <see cref="ISystem.Configure"/> does with the builder.</param>
/// <param name="run">What <see cref="ISystem.Run"/> does with the context.</param>
internal sealed class TestSystem(Action<SystemBuilder>? configure = null, RunAction? run = null) : ISystem
{
    /// <summary>Gets how many times <see cref="ISystem.Configure"/> was called.</summary>
    public int ConfigureCount { get; private set; }

    /// <summary>Gets the builder from the last <see cref="ISystem.Configure"/> call.</summary>
    public SystemBuilder? LastBuilder { get; private set; }

    /// <summary>Gets how many times <see cref="ISystem.Run"/> was called, runs that threw included.</summary>
    public int RunCount { get; private set; }

    public void Configure(SystemBuilder builder)
    {
        ConfigureCount++;
        LastBuilder = builder;
        configure?.Invoke(builder);
    }

    public void Run(in SystemContext context)
    {
        RunCount++;
        run?.Invoke(in context);
    }
}
