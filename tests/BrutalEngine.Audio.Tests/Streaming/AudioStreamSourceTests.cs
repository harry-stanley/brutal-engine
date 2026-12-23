using System;
using BrutalEngine.Audio.Tests.Backend;
using Xunit;

namespace BrutalEngine.Audio.Tests.Streaming;

public sealed class AudioStreamSourceTests
{
    [Fact]
    public void Interface_MatchesTheNote()
    {
        // Written from docs/design/audio.md section 5, "Streaming".
        Type type = typeof(IAudioStreamSource);

        Assert.True(type.IsInterface);
        Assert.True(type.IsPublic);
        Assert.Equal("BrutalEngine.Audio", type.Namespace);
        Assert.Equal([typeof(IDisposable)], type.GetInterfaces());
        Assert.Equal(
            [
                "BrutalEngine.Audio.AudioFormat Format { get; }",
                "BrutalEngine.Core.Result Start(in BrutalEngine.Audio.AudioStreamStart start)",
                "BrutalEngine.Core.Result<System.Int32> Read(System.Span<System.Single> destination)",
            ],
            Signatures.DeclaredMembers(type));

        // A member with a default body could be forgotten by an implementation without an error.
        Assert.All(type.GetMethods(), method => Assert.True(method.IsAbstract, method.Name));
    }
}
