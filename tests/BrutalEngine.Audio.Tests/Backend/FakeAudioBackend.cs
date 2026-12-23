using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Tests.Backend;

/// <summary>
/// A test-local backend written only against the documented contract: it opens <see cref="FakeAudioDevice"/>s, whose
/// own thread pulls whole frames from the renderer between <c>Start</c> and <c>Dispose</c>.
/// </summary>
internal sealed class FakeAudioBackend(AudioDeviceInfo[] devices) : IAudioBackend
{
    /// <summary>The period a device gets when the request names none.</summary>
    public const int DefaultBufferFrames = 512;

    /// <summary>The name and rate of the system default device, which has no entry in the device list.</summary>
    public static readonly AudioDeviceInfo DefaultDevice = new("Fake default", new AudioFormat(48_000, 2));

    public string Name => "fake";

    public AudioCodecs Codecs => AudioCodecs.None;

    public Result<IAudioDevice> OpenDevice(in AudioDeviceRequest request, IAudioRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        AudioDeviceInfo info = DefaultDevice;
        if (request.DeviceName is not null && !TryFind(request.DeviceName, out info))
        {
            return new EngineError(ErrorKind.NotFound, "No playback device has that name.");
        }

        AudioFormat format = new(request.SampleRate ?? info.PreferredFormat.SampleRate, 2);
        return new Result<IAudioDevice>(
            new FakeAudioDevice(info.Name, format, request.BufferFrames ?? DefaultBufferFrames, renderer));
    }

    public void GetPlaybackDevices(List<AudioDeviceInfo> destination)
    {
        destination.Clear();
        destination.AddRange(devices);
    }

    public Result<IAudioDecoder> CreateDecoder(in AudioDecoderRequest request) =>
        new EngineError(ErrorKind.Unsupported, $"The fake backend can't decode {request.Codec}.");

    public void Dispose()
    {
    }

    private bool TryFind(string name, out AudioDeviceInfo info)
    {
        foreach (AudioDeviceInfo device in devices)
        {
            if (string.Equals(device.Name, name, StringComparison.Ordinal))
            {
                info = device;
                return true;
            }
        }

        info = default;
        return false;
    }
}
