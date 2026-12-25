using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Audio.Tests.Mixing;
using BrutalEngine.Core;
using CsCheck;
using Xunit;
using static BrutalEngine.Audio.Tests.Streaming.StreamVoiceTests;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>How a cooked stream is opened, read, checked and given back.</summary>
public sealed class CookedStreamTests
{
    // The encoded bytes are 8, which the backend's decoder doesn't look at.
    private static readonly StreamPayloadWriter _payload = new() { FrameCount = 1_000, LoopStart = 10 };

    // What is heard, with the passes on a thread that isn't the owner's, where the backend's Codecs throws.
    [Theory]
    [InlineData(2, 48_000, 1_000, 0, 0, -1, "")]
    [InlineData(1, 22_050, 1_000, 0, 0, -1, "")]
    [InlineData(2, 192_000, 9_000, 1, 0, -1, "in pieces")]
    [InlineData(2, 48_000, 1_000, 999, 0, -1, "can't seek")]
    [InlineData(1, 48_000, 1_000, 999, 3, 999, "in pieces, can't seek")]
    [InlineData(2, 48_000, 1_000, 5, 3, -1, "behind other bytes")]
    [InlineData(2, 48_000, 1_000, 0, 3, 0, "")]
    [InlineData(2, 48_000, 9_000, 20, 3, 8_000, "")]
    [InlineData(2, 48_000, 1_000, 0, -1, -1, "")]
    [InlineData(1, 48_000, 1_000, 999, -1, 999, "behind other bytes, can't seek")]
    public void ValidPayload_Plays(byte channels, int rate, int frames, int start, int loops, int loopStart, string how)
    {
        StreamPayloadWriter writer = _payload with { Channels = channels, SampleRate = (uint)rate, FrameCount = (ulong)frames };
        List<int> order = MixerTests.PlayOrder(frames, start, loopStart < 0 ? 10 : loopStart, loops, 40_000);
        AudioPlayOptions options = new() { StartFrame = start, Loops = loops, LoopStartFrame = loopStart };
        using PayloadStream payload = Stream(writer, how);
        DecodingBackend backend = new();
        using EngineRig rig = new(sampleRate: rate, backend: backend) { PassesElsewhere = true };
        int blocks = rig.EngineMemory.LiveAllocationCount;

        IAudioStreamSource source = rig.Engine.OpenStream(payload);

        Assert.Equal((0, 0, 1), (payload.Calls.Count, backend.Requests.Count, backend.CodecReads));
        AudioVoice voice = rig.Engine.Play(source, options);
        float[] heard = rig.RenderStreams((Math.Min(order.Count, 30_000) + 255) / 256 * 256);

        // A source of the same samples sounds the same.
        using EngineRig other = new(sampleRate: rate);
        ScriptedSource same = new("a", null, order.Count, channels, rate) { Sample = i => (2 * order[(int)(i / channels)]) + (i % channels) };
        _ = other.Engine.Play(same, new AudioPlayOptions());
        Assert.Equal(other.RenderStreams(heard.Length / 2), heard);
        Assert.Contains(heard, sample => sample != 0f);

        // The decoder got the bytes and the request.
        AudioDecoderRequest request = Assert.Single(backend.Requests);
        Assert.Equal(writer.Encoded, backend.Encoded);
        Assert.Equal(
            new AudioDecoderRequest(
                AudioCodec.Vorbis, request.Data, 8, new AudioFormat(rate, channels), new AudioStreamStart(start, loops, loopStart < 0 ? 10 : loopStart), frames),
            request);
        Assert.Equal((1, 1), (payload.Disposals, backend.CodecReads));

        if (loops < 0)
        {
            Assert.Equal((AudioVoiceState.Playing, 0), (rig.Engine.GetState(voice), backend.Disposals));
            Assert.True(rig.Engine.Stop(voice));
            _ = rig.RenderStreams(1_024);
        }
        else
        {
            _ = rig.RenderStreams(1_024);
            Assert.Equal([Finished(voice, AudioFinishReason.Ended, order.Count)], rig.Events);

            // No frame behind the last one is asked for.
            Assert.Equal(order.Count, backend.Asked.Sum());
        }

        Assert.Equal((1, 1, blocks), (payload.Disposals, backend.Disposals, rig.EngineMemory.LiveAllocationCount));
    }

    // Cut inside the header, at its end and in the encoded bytes, and a byte too long. A row with a claim has a stream that says
    // another length than it has.
    [Theory]
    [InlineData(0, null, "", "0 bytes, shorter than the 32-byte header")]
    [InlineData(1, null, "can't seek", "1 bytes, shorter than the 32-byte header")]
    [InlineData(31, null, "in pieces", "31 bytes, shorter than the 32-byte header")]
    [InlineData(31, null, "can't seek", "31 bytes, shorter than the 32-byte header")]
    [InlineData(32, null, "", "EncodedLength 8, but 0 bytes follow the header")]
    [InlineData(32, null, "can't seek", "EncodedLength 8, but 0 bytes follow the header")]
    [InlineData(39, null, "behind other bytes", "EncodedLength 8, but 7 bytes follow the header")]
    [InlineData(39, null, "in pieces, can't seek", "EncodedLength 8, but 7 bytes follow the header")]
    [InlineData(39, 40, "", "EncodedLength 8, but 7 bytes follow the header")]
    [InlineData(41, null, "", "EncodedLength 8, but 9 bytes follow the header")]
    [InlineData(41, null, "in pieces, behind other bytes", "EncodedLength 8, but 9 bytes follow the header")]
    [InlineData(41, null, "can't seek", "EncodedLength 8, but more bytes follow the header")]
    [InlineData(41, null, "in pieces, can't seek", "EncodedLength 8, but more bytes follow the header")]
    [InlineData(41, 40, "", "EncodedLength 8, but more bytes follow the header")]
    public void CutOrLongPayload_Fails(int length, int? claim, string how, string message)
    {
        byte[] bytes = [.. (_payload with { Encoded = [3, 1, 4, 1, 5, 9, 2, 6, 0], EncodedLength = 8 }).Write().Take(length)];
        using PayloadStream payload = Stream(bytes, how, claim);
        DecodingBackend backend = new();
        using EngineRig rig = new(backend: backend);
        int allocations = rig.Allocator.Allocations;
        int blocks = rig.EngineMemory.LiveAllocationCount;
        using IAudioStreamSource source = rig.Engine.OpenStream(payload);

        Assert.True(source.Start(default).TryGetError(out EngineError error));

        Assert.Equal(new EngineError(ErrorKind.InvalidData, "stream payload: " + message), error);
        Assert.Equal((1, 0, blocks), (payload.Disposals, backend.Requests.Count, rig.EngineMemory.LiveAllocationCount));

        // No memory for a payload that can tell its length.
        bool isTold = length < 32 || (claim is null && payload.CanSeek);
        Assert.Equal(isTold ? 0 : 1, rig.Allocator.Allocations - allocations);
    }

    // The longest one asks for its memory, and one that has no such length doesn't.
    [Theory]
    [InlineData(134_217_728, 134_217_760L, 1)]
    [InlineData(134_217_728, 134_217_759L, 0)]
    [InlineData(134_217_728, 134_217_761L, 0)]
    [InlineData(134_217_729, 134_217_761L, 0)]
    public void LongestPayload_IsAskedForOnce(int encoded, long length, int requests)
    {
        using PayloadStream payload = Stream((_payload with { EncodedLength = (ulong)encoded }).Write(), "", length);
        int asked = 0;
        using EngineRig rig = new(backend: new DecodingBackend());
        using IAudioStreamSource source = rig.Engine.OpenStream(payload);
        rig.Allocator.FailAfter = 0;
        rig.Allocator.BeforeNext = () => asked++;

        Exception? thrown = Record.Exception(() => Assert.True(source.Start(default).TryGetError(out EngineError error) && error.Kind == ErrorKind.InvalidData));

        Assert.Equal((requests, requests == 1), (asked, thrown is InsufficientMemoryException));
        Assert.Equal(1, payload.Disposals);
    }

    // The kind of the error and its message, or no kind for an exception that passes through. Whoever holds the source then disposes it.
    [Theory]
    [InlineData("Read 1", ErrorKind.Io, "disk gone")]
    [InlineData("Length 1", ErrorKind.Io, "disk gone")]
    [InlineData("Position 1", ErrorKind.Io, "disk gone")]
    [InlineData("Read 2", ErrorKind.Io, "disk gone")]
    [InlineData("Read 3", ErrorKind.Io, "disk gone")]
    [InlineData("Dispose 1", ErrorKind.Io, "disk gone")]
    [InlineData("header", ErrorKind.InvalidData, "stream payload: Version 0, expected 1")]
    [InlineData("header, Dispose 1", ErrorKind.InvalidData, "stream payload: Version 0, expected 1")]
    [InlineData("memory", null, "Injected allocation failure.")]
    [InlineData("memory, Dispose 1", null, "Injected allocation failure.")]
    [InlineData("start frame", ErrorKind.InvalidData, "stream payload: StartFrame 1000, expected 0 to 999")]
    [InlineData("loop start frame", ErrorKind.InvalidData, "stream payload: LoopStartFrame 1000, expected 0 to 999")]
    [InlineData("start frame, loop start frame", ErrorKind.InvalidData, "stream payload: StartFrame 1000, expected 0 to 999")]
    [InlineData("start frame below 0", ErrorKind.InvalidData, "stream payload: StartFrame -1, expected 0 to 999")]
    [InlineData("loop start frame below 0", ErrorKind.InvalidData, "stream payload: LoopStartFrame -2, expected 0 to 999")]
    [InlineData("backend fails", ErrorKind.Native, "no decoder")]
    [InlineData("backend throws", null, "no such file")]
    public void FailedStep_LeavesNothing(string step, ErrorKind? kind, string message)
    {
        Dictionary<string, int> seen = [];
        using PayloadStream payload = Stream(_payload with { Version = step[0] == 'h' ? (ushort)0 : (ushort)1 }, "");
        payload.OnCall = call =>
        {
            seen[call] = seen.GetValueOrDefault(call) + 1;
            if (step.EndsWith($"{call} {seen[call]}", StringComparison.Ordinal))
            {
                throw new InvalidDataException("disk gone");
            }
        };
        DecodingBackend backend = new()
        {
            OnCreate = _ => step switch
            {
                "backend fails" => new EngineError(ErrorKind.Native, "no decoder"),
                "backend throws" => throw new FileNotFoundException("no such file"),
                _ => Result.Success,
            },
        };
        using EngineRig rig = new(backend: backend);
        int blocks = rig.EngineMemory.LiveAllocationCount;
        IAudioStreamSource source = rig.Engine.OpenStream(payload);
        rig.Allocator.FailAfter = step[0] == 'm' ? 0 : -1;
        bool isBelow = step.EndsWith("below 0", StringComparison.Ordinal);
        AudioStreamStart start = new(
            step[0] != 's' ? 0 : isBelow ? -1 : 1_000, 0, !step.Contains("loop start frame", StringComparison.Ordinal) ? -1 : isBelow ? -2 : 1_000);
        EngineError error = default;

        Exception? thrown = Record.Exception(() => Assert.True(source.Start(in start).TryGetError(out error)));

        Assert.Equal(kind is null ? step[0] == 'm' ? typeof(InsufficientMemoryException) : typeof(FileNotFoundException) : null, thrown?.GetType());
        Assert.Equal((kind ?? ErrorKind.Unspecified, message), (error.Kind, thrown?.Message ?? error.Message));
        Assert.Equal((1, 0, blocks), (payload.Disposals, backend.Disposals, rig.EngineMemory.LiveAllocationCount));
        Assert.Equal(step[0] == 'b' ? 1 : 0, backend.Requests.Count);
        source.Dispose();
        Assert.Equal((1, 0, blocks), (payload.Disposals, backend.Disposals, rig.EngineMemory.LiveAllocationCount));
    }

    // A decoder that ends too early, exactly or not at all; -1 is one that goes on. An early end is an error of the read it comes
    // in, so what the reads of 4,096 frames before it gave is heard.
    [Theory]
    [InlineData(0, 0, -1, 1_000, null)]
    [InlineData(0, 0, -1, -1, null)]
    [InlineData(0, 0, -1, 999, "stream ended at frame 999 of 1000")]
    [InlineData(0, 0, -1, 0, "stream ended at frame 0 of 1000")]
    [InlineData(999, 0, -1, 1, null)]
    [InlineData(999, 0, -1, 0, "stream ended at frame 0 of 1")]
    [InlineData(0, 3, -1, 3_970, null)]
    [InlineData(0, 3, -1, -1, null)]
    [InlineData(0, 3, -1, 3_969, "stream ended at frame 3969 of 3970")]
    [InlineData(0, 3, -1, 1_000, "stream ended at frame 1000 of 3970")]
    [InlineData(5, 3, 999, 998, null)]
    [InlineData(5, 3, 999, 997, "stream ended at frame 997 of 998")]
    [InlineData(0, 9, 0, 10_000, null)]
    [InlineData(0, 9, 0, 9_999, "stream ended at frame 9999 of 10000")]
    [InlineData(0, -1, 0, 5_000, "stream ended at frame 5000, but it loops without end")]
    public void DecoderLength_IsChecked(int start, int loops, int loopStart, int endsAt, string? message)
    {
        using PayloadStream payload = Stream(_payload, "");
        DecodingBackend backend = new() { EndsAt = endsAt < 0 ? null : endsAt };
        using EngineRig rig = new(backend: backend);
        AudioVoice voice = rig.Engine.Play(
            rig.Engine.OpenStream(payload), new AudioPlayOptions { StartFrame = start, Loops = loops, LoopStartFrame = loopStart });

        _ = rig.RenderStreams(12_800);

        if (message is null)
        {
            Assert.Equal([Finished(voice, AudioFinishReason.Ended, 1_000 - start + (loops * (1_000L - (loopStart < 0 ? 10 : loopStart))))], rig.Events);
        }
        else
        {
            Assert.Equal(
                [
                    new AudioEvent(AudioEventKind.StreamFailed, voice, AudioFinishReason.None, default, new EngineError(ErrorKind.InvalidData, message)),
                    Finished(voice, AudioFinishReason.Failed, endsAt / 4_096 * 4_096),
                ],
                rig.Events);
        }

        Assert.Equal(1, backend.Disposals);
    }

    // The longest file there can be, with its own loop start at its last frame but one. Where the sound is too long to be read
    // here, the decoder ends early, and the message has the length.
    [Theory]
    [InlineData(long.MaxValue - 1, 0, 0, -1, 1, null)]
    [InlineData(long.MaxValue - 1, 3, long.MaxValue - 3, -1, 10, null)]
    [InlineData(long.MaxValue - 3, 0, long.MaxValue - 1, -1, 3, null)]
    [InlineData(long.MaxValue - 3, int.MaxValue, long.MaxValue - 1, 10, 0, "stream ended at frame 10 of 2147483650")]
    [InlineData(long.MaxValue - 3, int.MaxValue, -1, 10, 0, "stream ended at frame 10 of 4294967297")]
    [InlineData(0, 0, 0, 10, 0, "stream ended at frame 10 of 9223372036854775807")]
    [InlineData(0, 2, 0, 10, 0, "stream ended at frame 10 of 27670116110564327421")]
    [InlineData(0, int.MaxValue, 0, 10, 0, "stream ended at frame 10 of 19807040628566084396238503936")]
    [InlineData(0, -1, 0, 10, 0, "stream ended at frame 10, but it loops without end")]
    public void LongestSound_KeepsItsLength(long start, int loops, long loopStart, int endsAt, int frames, string? message)
    {
        using PayloadStream payload = Stream(_payload with { FrameCount = long.MaxValue, LoopStart = long.MaxValue - 2 }, "");
        using EngineRig rig = new(backend: new DecodingBackend { EndsAt = endsAt < 0 ? null : endsAt });
        using IAudioStreamSource source = rig.Engine.OpenStream(payload);
        Assert.True(source.Start(new AudioStreamStart(start, loops, loopStart)).IsSuccess);

        int given = 0;
        float[] block = new float[7 * 2];
        Result<int> read = source.Read(block);
        for (; read is { IsSuccess: true, Value: 7 } && given < 100; read = source.Read(block))
        {
            given += 7;
        }

        Assert.Equal(message, read.TryGetError(out EngineError error) ? error.Message : null);
        if (message is null)
        {
            Assert.Equal(frames, given + read.Value);
            Assert.Equal(0, source.Read(block).Value);
        }
    }

    // The decoder and its bytes are freed at once, and the first error counts.
    [Theory]
    [InlineData("fails", false, "lost sync")]
    [InlineData("fails", true, "lost sync")]
    [InlineData("throws", false, "lost it")]
    [InlineData("throws", true, "lost it")]
    [InlineData("gives -1", false, "The decoder gave -1 frames where 1000 were asked for.")]
    [InlineData("gives 1001", false, "The decoder gave 1001 frames where 1000 were asked for.")]
    [InlineData("ends early", true, "stream ended at frame 999 of 1000")]
    public void FailedRead_LeavesNothing(string what, bool disposalThrows, string message)
    {
        DecodingBackend backend = new()
        {
            OnDecode = frames => what switch
            {
                "fails" => new EngineError(ErrorKind.Native, "lost sync"),
                "throws" => throw new InvalidDataException("lost it"),
                "gives -1" => -1,
                "gives 1001" => frames + 1,
                _ => frames - 1,
            },
            OnDispose = () => _ = disposalThrows ? throw new InvalidOperationException("Not this one.") : 0,
        };
        using PayloadStream payload = Stream(_payload, "");
        using EngineRig rig = new(backend: backend);
        int blocks = rig.EngineMemory.LiveAllocationCount;
        IAudioStreamSource source = rig.Engine.OpenStream(payload);
        Assert.True(source.Start(default).IsSuccess);
        Assert.Equal((new AudioFormat(48_000, 2), blocks + 1), (source.Format, rig.EngineMemory.LiveAllocationCount));
        EngineError error = default;

        Exception? thrown = Record.Exception(() => Assert.True(source.Read(new float[4_096 * 2]).TryGetError(out error)));

        Assert.Equal(what == "throws" ? typeof(InvalidDataException) : null, thrown?.GetType());
        ErrorKind kind = what switch { "throws" => ErrorKind.Unspecified, "fails" => ErrorKind.Native, _ => ErrorKind.InvalidData };
        Assert.Equal((kind, message), (error.Kind, thrown?.Message ?? error.Message));
        Assert.Equal((1, blocks), (backend.Disposals, rig.EngineMemory.LiveAllocationCount));
        _ = Assert.Throws<InvalidOperationException>(() => source.Read(new float[2]));
        source.Dispose();
        Assert.Equal((1, 1, blocks), (backend.Disposals, payload.Disposals, rig.EngineMemory.LiveAllocationCount));
    }

    // In every state: never started, started, and refused by a play that finds no room. A decoder that throws keeps nothing else
    // from being freed, and the exception is the caller's.
    [Theory]
    [InlineData("opened")]
    [InlineData("opened, engine disposed")]
    [InlineData("started")]
    [InlineData("started, decoder throws")]
    [InlineData("rejected")]
    public void Dispose_FreesEachOnce(string state)
    {
        Action onDispose = () => { };
        DecodingBackend backend = new() { OnDispose = () => onDispose() };
        using PayloadStream payload = Stream(_payload, "");
        using EngineRig rig = new(backend: backend);
        IAudioStreamSource source = rig.Engine.OpenStream(payload);
        Assert.Empty(payload.Calls);
        bool isStarted = state.StartsWith("started", StringComparison.Ordinal);
        int blocks = rig.EngineMemory.LiveAllocationCount;
        onDispose = () =>
        {
            // The decoder can still read its bytes.
            Assert.Equal(blocks + 1, rig.EngineMemory.LiveAllocationCount);
            _ = state.EndsWith("throws", StringComparison.Ordinal) ? throw new InvalidTimeZoneException("stuck") : 0;
        };
        if (isStarted)
        {
            Assert.True(source.Start(default).IsSuccess);

            // A second start changes nothing.
            _ = Assert.Throws<InvalidOperationException>(() => source.Start(default));
            Assert.Equal(2, source.Read(new float[4]).Value);
        }
        else if (state == "rejected")
        {
            _ = rig.Engine.Play(new ScriptedSource("a", null, 100), new AudioPlayOptions());
            blocks++;
            Assert.False(rig.Engine.IsPlaying(rig.Engine.Play(source, new AudioPlayOptions())));
            Assert.Equal(["Dispose"], payload.Calls);
        }
        else if (state != "opened")
        {
            rig.Engine.Dispose();
            blocks = 0;
        }

        int frees = rig.Allocator.Frees;
        Exception? thrown = Record.Exception(source.Dispose);

        Assert.Equal(state.EndsWith("throws", StringComparison.Ordinal) ? typeof(InvalidTimeZoneException) : null, thrown?.GetType());
        source.Dispose();
        Assert.Equal((1, isStarted ? 1 : 0, blocks), (payload.Disposals, backend.Disposals, rig.EngineMemory.LiveAllocationCount));

        // Any thread may dispose one that was never started, also when the allocator is gone: so it isn't called.
        Assert.Equal(isStarted ? 1 : 0, rig.Allocator.Frees - frees);
        _ = Assert.Throws<InvalidOperationException>(() => source.Start(default));
        _ = Assert.Throws<InvalidOperationException>(() => source.Read(new float[2]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingCodec_FailsTheVoice(bool hasBackend)
    {
        DecodingBackend backend = new() { Supported = AudioCodecs.None };
        using PayloadStream payload = Stream(_payload, "");
        using EngineRig rig = new(backend: hasBackend ? backend : null);
        int blocks = rig.EngineMemory.LiveAllocationCount;
        AudioVoice voice = rig.Engine.Play(rig.Engine.OpenStream(payload), new AudioPlayOptions());
        int allocations = rig.Allocator.Allocations;

        _ = rig.RenderStreams(1_024);

        EngineError error = new(ErrorKind.Unsupported, "stream payload: Codec 1 (Vorbis), which the audio backend can't decode");
        Assert.Equal(
            [new AudioEvent(AudioEventKind.StreamFailed, voice, AudioFinishReason.None, default, error), Finished(voice, AudioFinishReason.Failed, 0)],
            rig.Events);
        Assert.Equal((1, 0, 0), (payload.Disposals, backend.Requests.Count, rig.Allocator.Allocations - allocations));
        Assert.Equal(blocks, rig.EngineMemory.LiveAllocationCount);

        // A game's own source plays there.
        AudioVoice own = rig.Engine.Play(new ScriptedSource("a", null, 100_000), new AudioPlayOptions());
        Assert.Contains(rig.RenderStreams(1_024), sample => sample != 0f);
        Assert.True(rig.Engine.IsPlaying(own));
    }

    // The thread and the disposal are the rows of AudioEngineTests.
    [Theory]
    [InlineData("null", typeof(ArgumentNullException))]
    [InlineData("can't be read", typeof(ArgumentException))]
    [InlineData("backend throws", typeof(WrongThreadException))]
    [InlineData("engine disposed", typeof(ObjectDisposedException))]
    public void OpenStream_Misuse(string what, Type type)
    {
        DecodingBackend? backend = null;
        Thread elsewhere = new(() => backend = new DecodingBackend());
        elsewhere.Start();
        elsewhere.Join();
        using PayloadStream payload = new(_payload.Write()) { IsReadable = what != "can't be read" };
        using EngineRig rig = new(backend: what == "backend throws" ? backend : null);
        if (what == "engine disposed")
        {
            rig.Engine.Dispose();
        }

        Exception thrown = Assert.ThrowsAny<Exception>(() => rig.Engine.OpenStream(what == "null" ? null! : payload));

        Assert.IsType(type, thrown);
        Assert.Equal(thrown is ArgumentException ? "payload" : null, (thrown as ArgumentException)?.ParamName);
        Assert.Equal((0, 0), (payload.Calls.Count, payload.Disposals));
    }

    // Before the options are looked at, and before anything changes.
    [Theory]
    [InlineData(1f)]
    [InlineData(9f)]
    public void SourceOfAnotherEngine_IsRefused(float pitch)
    {
        using PayloadStream payload = Stream(_payload, "");
        using EngineRig rig = new(backend: new DecodingBackend());
        using EngineRig other = new(backend: new DecodingBackend());
        IAudioStreamSource source = rig.Engine.OpenStream(payload);
        int allocations = other.Allocator.Allocations;

        ArgumentException thrown = Assert.Throws<ArgumentException>(() => other.Engine.Play(source, new AudioPlayOptions { Pitch = pitch }));

        Assert.Equal("source", thrown.ParamName);
        Assert.Equal((0, 0, 0), (other.Engine.LiveVoices, other.Engine.VoicesRejected, other.Allocator.Allocations - allocations));
        Assert.Empty(payload.Calls);

        // It's still good for its own engine.
        AudioVoice voice = rig.Engine.Play(source, new AudioPlayOptions());
        _ = rig.RenderStreams(1_280);
        Assert.Equal([Finished(voice, AudioFinishReason.Ended, 1_000)], rig.Events);
    }

    // A stream that knows only arrays rents one as large as what it is asked for.
    [Theory]
    [InlineData("")]
    [InlineData("in pieces")]
    public void LargePayload_IsReadBitByBit(string how)
    {
        byte[] encoded = [.. Enumerable.Range(0, 200_003).Select(i => (byte)(i * 7 / 3))];
        using PayloadStream payload = Stream(_payload with { Encoded = encoded }, how);
        DecodingBackend backend = new();
        using EngineRig rig = new(backend: backend);
        using IAudioStreamSource source = rig.Engine.OpenStream(payload);

        Assert.True(source.Start(default).IsSuccess);

        Assert.Equal(encoded, backend.Encoded);
        Assert.Equal(65_536, payload.MostAsked);
    }

    [Theory]
    [InlineData("gives -1", "The payload's stream gave -1 bytes where 32 were asked for.")]
    [InlineData("gives 33", "The payload's stream gave 33 bytes where 32 were asked for.")]
    [InlineData("throws", "")]
    public void BadStream_IsAnIoFailure(string what, string message)
    {
        string text = new('x', 5_000);
        using PayloadStream payload = new(_payload.Write())
        {
            Count = count => what switch { "gives -1" => -1, "gives 33" => count + 1, _ => throw new NotSupportedException(text) },
        };
        using EngineRig rig = new(backend: new DecodingBackend());
        using IAudioStreamSource source = rig.Engine.OpenStream(payload);

        Assert.True(source.Start(default).TryGetError(out EngineError error));

        Assert.Equal(new EngineError(ErrorKind.Io, what == "throws" ? text[..1_024] : message), error);
    }

    [Fact]
    public void AnyPayload_NeverThrows()
    {
        // Half the payloads are a valid one with a few bytes changed.
        Gen.Select(Gen.OneOf(Gen.Byte.Array[0, 64], StreamPayloadHeaderTests.Changed(_payload.Write())), Gen.Bool, Gen.Int[1, 50], Gen.Int[0, 1_200], Gen.Int[-1, 3]).Sample(
            (bytes, seeks, piece, start, loops) =>
            {
                using PayloadStream payload = new(bytes) { Seeks = seeks, Piece = piece };
                using EngineRig rig = new(backend: new DecodingBackend());
                using IAudioStreamSource source = rig.Engine.OpenStream(payload);
                Result started = source.Start(new AudioStreamStart(start, loops, -1));
                Assert.Equal(1, payload.Disposals);
                if (started.TryGetError(out EngineError error))
                {
                    Assert.True(error.Kind is ErrorKind.InvalidData or ErrorKind.Unsupported, error.Message);
                    return;
                }

                Assert.True(source.Read(new float[source.Format.Channels * 100]).Value is > 0 and <= 100);
            },
            iter: 1_000);
    }

    [Fact]
    public void Reads_DoNotAllocate()
    {
        // From the first read to the one behind the end, without a warm-up.
        using PayloadStream payload = Stream(_payload with { FrameCount = 4_000_000 }, "");
        using EngineRig rig = new(backend: new DecodingBackend());
        using IAudioStreamSource source = rig.Engine.OpenStream(payload);
        Assert.True(source.Start(new AudioStreamStart(0, 1, 2_000_000)).IsSuccess);
        float[] block = new float[4_096 * 2];
        long frames = 0;

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int read = 4_096; read == 4_096 && frames < 7_000_000; frames += read)
        {
            read = source.Read(block).Value;
        }

        frames += source.Read(block).Value;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((0, 6_000_000), (allocated, frames));
    }

    private static PayloadStream Stream(StreamPayloadWriter payload, string how, long? claim = null) => Stream(payload.Write(), how, claim);

    private static PayloadStream Stream(byte[] payload, string how, long? claim = null)
    {
        int start = how.Contains("behind other bytes", StringComparison.Ordinal) ? 5 : 0;
        return new([.. Enumerable.Repeat((byte)1, start), .. payload], start)
        {
            Piece = how.Contains("in pieces", StringComparison.Ordinal) ? 1 : int.MaxValue,
            Seeks = !how.Contains("can't seek", StringComparison.Ordinal),
            ClaimedLength = claim,
        };
    }
}
