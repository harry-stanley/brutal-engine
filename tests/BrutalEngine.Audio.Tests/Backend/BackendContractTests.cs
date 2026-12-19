using System;
using System.Linq;
using BrutalEngine.Audio.Backend;
using Xunit;

namespace BrutalEngine.Audio.Tests.Backend;

public sealed class BackendContractTests
{
    [Theory]
    [InlineData(nameof(IAudioBackend))]
    [InlineData(nameof(IAudioDevice))]
    [InlineData(nameof(IAudioRenderer))]
    public void Interfaces_MatchNoteMembers(string name)
    {
        (Type type, Type[] bases, string[] members) = Expected(name);

        Assert.True(type.IsInterface);
        Assert.True(type.IsPublic);
        Assert.Equal("BrutalEngine.Audio.Backend", type.Namespace);
        Assert.Equal(bases, type.GetInterfaces());
        Assert.Equal([.. members.Order(StringComparer.Ordinal)], Signatures.DeclaredMembers(type));
    }

    // Written by hand from docs/design/audio.md section 2, "The backend interface" (CreateDecoder arrives with the
    // decoder contract and adds its row here).
    private static (Type Type, Type[] Bases, string[] Members) Expected(string name) => name switch
    {
        nameof(IAudioBackend) => (typeof(IAudioBackend), [typeof(IDisposable)],
        [
            "System.String! Name { get; }",
            "BrutalEngine.Audio.AudioCodecs Codecs { get; }",
            "BrutalEngine.Core.Result<BrutalEngine.Audio.Backend.IAudioDevice!> OpenDevice(in BrutalEngine.Audio.Backend.AudioDeviceRequest request, BrutalEngine.Audio.Backend.IAudioRenderer! renderer)",
            "System.Void GetPlaybackDevices(System.Collections.Generic.List<BrutalEngine.Audio.Backend.AudioDeviceInfo>! destination)",
        ]),
        nameof(IAudioDevice) => (typeof(IAudioDevice), [typeof(IDisposable)],
        [
            "BrutalEngine.Audio.AudioFormat Format { get; }",
            "System.Int32 BufferFrames { get; }",
            "System.String! Name { get; }",
            "System.Void Start()",
            "BrutalEngine.Audio.Backend.AudioDevicePoll Poll()",
        ]),
        nameof(IAudioRenderer) => (typeof(IAudioRenderer), [],
        [
            "System.Void Render(System.Span<System.Single> destination)",
        ]),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No member table for that interface."),
    };
}
