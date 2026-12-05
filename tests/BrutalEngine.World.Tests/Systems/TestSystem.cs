using System;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>A system whose <see cref="ISystem.Configure"/> runs a given action and counts its calls.</summary>
/// <param name="configure">What <see cref="ISystem.Configure"/> does with the builder.</param>
internal sealed class TestSystem(Action<SystemBuilder>? configure = null) : ISystem
{
    /// <summary>Gets how many times <see cref="ISystem.Configure"/> was called.</summary>
    public int ConfigureCount { get; private set; }

    /// <summary>Gets the builder from the last <see cref="ISystem.Configure"/> call.</summary>
    public SystemBuilder? LastBuilder { get; private set; }

    public void Configure(SystemBuilder builder)
    {
        ConfigureCount++;
        LastBuilder = builder;
        configure?.Invoke(builder);
    }

    public void Run(in SystemContext context) => throw new InvalidOperationException("The schedule tests never run systems.");
}
