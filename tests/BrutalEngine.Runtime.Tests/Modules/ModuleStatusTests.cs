using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Modules;

public sealed class ModuleStatusTests
{
    [Fact]
    public void Constructor_KeepsValues()
    {
        var error = new EngineError(ErrorKind.Io, "no device");

        var status = new ModuleStatus("audio", ModuleState.Degraded, error);

        Assert.Equal("audio", status.Name);
        Assert.Equal(ModuleState.Degraded, status.State);
        Assert.Equal(error, status.Error);
    }

    [Fact]
    public void Default_IsRegisteredWithNoNameOrError()
    {
        ModuleStatus status = default;

        Assert.Null(status.Name);
        Assert.Equal(ModuleState.Registered, status.State);
        Assert.Null(status.Error);
    }

    [Fact]
    public void Equality_ComparesNameStateAndError()
    {
        var status = new ModuleStatus("audio", ModuleState.Degraded, new EngineError(ErrorKind.Io, "no device"));

        Assert.Equal(status, new ModuleStatus("audio", ModuleState.Degraded, new EngineError(ErrorKind.Io, "no device")));
        Assert.NotEqual(status, status with { Name = "Audio" });
        Assert.NotEqual(status, status with { State = ModuleState.Stopped });
        Assert.NotEqual(status, status with { Error = new EngineError(ErrorKind.Io, "other") });
        Assert.NotEqual(status, status with { Error = null });
    }
}
