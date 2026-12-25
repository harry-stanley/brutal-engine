using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Backend;
using BrutalEngine.Audio.Tests.Mixing;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Engine;

public sealed class AudioEngineTests : IDisposable
{
    private const int CommandBytes = 64;
    private const int EventEntryBytes = 24;
    private const int VoiceReportBytes = 16;

    // The command ring, the staging buffer, the audio-event ring, the voices' reports, the buses and the mixer's block.
    private const int EngineBlocks = 6;

    // The same with the default setup, whose limiter has a block too.
    private const int DefaultBlocks = EngineBlocks + 1;

    // Written by hand from docs/design/audio.md section 1, "The engine": each later row adds its members here.
    private static readonly string[] _noteMembers =
    [
        "BrutalEngine.Audio.AudioBus GetBus(System.String! name)",
        "BrutalEngine.Audio.AudioBus Master { get; }",
        "BrutalEngine.Audio.AudioFormat OutputFormat { get; }",
        "BrutalEngine.Audio.AudioMixerSetup! Setup { get; }",
        "BrutalEngine.Audio.AudioTime Time { get; }",
        "BrutalEngine.Audio.AudioVoice Play(BrutalEngine.Audio.AudioClip! clip, in BrutalEngine.Audio.AudioPlayOptions options)",
        "BrutalEngine.Audio.AudioVoice Play(BrutalEngine.Audio.IAudioStreamSource! source, in BrutalEngine.Audio.AudioPlayOptions options)",
        "BrutalEngine.Audio.AudioVoiceState GetState(BrutalEngine.Audio.AudioVoice voice)",
        "BrutalEngine.Audio.IAudioStreamSource! OpenStream(System.IO.Stream! payload)",
        "BrutalEngine.Core.Result SetBusEffect(BrutalEngine.Audio.AudioBus bus, System.Int32 slot, in BrutalEngine.Audio.Effects.AudioEffectSettings settings)",
        "BrutalEngine.Core.Result ApplySetup(BrutalEngine.Audio.AudioMixerSetup! setup, System.Collections.Generic.IReadOnlyDictionary<System.String!, System.Func<BrutalEngine.Audio.Effects.IAudioEffect!>!>? customEffects)",
        "System.ReadOnlySpan<BrutalEngine.Audio.AudioEvent> Events { get; }",
        "System.Boolean IsPlaying(BrutalEngine.Audio.AudioVoice voice)",
        "System.Boolean SetPan(BrutalEngine.Audio.AudioVoice voice, System.Single pan)",
        "System.Boolean SetPaused(BrutalEngine.Audio.AudioVoice voice, System.Boolean paused)",
        "System.Boolean SetPitch(BrutalEngine.Audio.AudioVoice voice, System.Single pitch)",
        "System.Boolean SetPosition(BrutalEngine.Audio.AudioVoice voice, System.Numerics.Vector2 position)",
        "System.Boolean SetVolume(BrutalEngine.Audio.AudioVoice voice, System.Single volume)",
        "System.Boolean Stop(BrutalEngine.Audio.AudioVoice voice)",
        "System.Boolean Stop(BrutalEngine.Audio.AudioVoice voice, BrutalEngine.Audio.AudioTime at, System.Single fadeSeconds)",
        "System.Boolean TryGetBus(System.String! name, out BrutalEngine.Audio.AudioBus bus)",
        "System.Void Update()",
    ];

    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly TrackingAllocator _tracking = new(new HeapAllocator(), nameof(AudioEngineTests));

    public static TheoryData<string> Members => [.. MembersButDispose.Select(row => row.Data), "Dispose"];

    public static TheoryData<string> MembersButDispose =>
    [
        "Backend", "OutputFormat", "Time", "Master", "Update", "Play", "Play(stream)", "OpenStream", "Stop", "Stop(at)", "SetPaused", "SetVolume", "SetPitch", "SetPan",
        "SetPosition", "IsPlaying", "GetState", "GetBus", "TryGetBus", "SetBusEffect", "Setup",
        "ApplySetup", "Events",
    ];

    public void Dispose()
    {
        _tracking.ThrowIfLeaks();
        _logger.Dispose();
    }

    [Theory]
    [InlineData(null, 48_000)]
    [InlineData(22_050, 22_050)]
    [InlineData(44_100, 44_100)]
    [InlineData(192_000, 192_000)]
    public void OutputFormat_ConfiguredOrDefault(int? sampleRate, int expectedRate)
    {
        using var engine = AudioEngine.Create(null, Options() with { SampleRate = sampleRate });

        Assert.Equal(new AudioFormat(expectedRate, 2), engine.OutputFormat);
        Assert.Equal(new AudioFormat(expectedRate, 2), ((IAudioEngine)engine).OutputFormat);
    }

    [Fact]
    public void Backend_Borrowed_NotDisposed()
    {
        CountingBackend backend = new();
        var engine = AudioEngine.Create(backend, Options() with { DeviceName = "Speakers", DeviceBufferFrames = 256 });

        Assert.Same(backend, engine.Backend);
        engine.Dispose();
        engine.Dispose();

        Assert.Equal(0, backend.DisposeCount);
        Assert.Equal(0, backend.OtherCalls);
    }

    [Fact]
    public void Allocator_Borrowed_NotDisposed()
    {
        DisposableAllocator allocator = new(_tracking);
        var engine = AudioEngine.Create(null, Options() with { Allocator = allocator });
        Assert.Equal(DefaultBlocks, allocator.Allocations);

        engine.Dispose();
        engine.Dispose();

        Assert.Equal(0, allocator.DisposeCount);
        Assert.Equal(DefaultBlocks, allocator.Frees);
    }

    [Fact]
    public void NullBackend_Creates()
    {
        using var engine = AudioEngine.Create(null, Options() with { SampleRate = 44_100 });

        Assert.Null(engine.Backend);
        Assert.Equal(new AudioFormat(44_100, 2), engine.OutputFormat);
        Assert.Equal(DefaultBlocks, _tracking.LiveAllocationCount);
    }

    [Fact]
    public void Dispose_FreesEverything_Idempotent()
    {
        var engine = AudioEngine.Create(null, Options() with { CommandCapacity = 512, MaxVoices = 100 });

        // The command ring and the staging buffer (512 slots of 64 bytes each), the audio-event ring (2 x 100 + 64 = 264,
        // rounded up to 512 slots of 24 bytes), the five buses, the limiter on master, the mixer's block and 100 times
        // a completion word and a frame, each 64-byte aligned.
        NativeAllocationInfo[] blocks = [.. _tracking.GetLiveAllocations()];
        nuint[] expected =
        [
            (nuint)(512 * CommandBytes), (nuint)(512 * CommandBytes), (nuint)(512 * EventEntryBytes), BusBytes(5), MixerBytes(100),
            (nuint)(100 * VoiceReportBytes), LimiterBytes,
        ];
        Assert.Equal(expected.Order(), blocks.Select(b => b.ByteCount).Order());
        Assert.All(blocks, b => Assert.Equal((nuint)64, b.Alignment));

        engine.Dispose();
        Assert.Equal(0, _tracking.LiveAllocationCount);

        engine.Dispose();
        Assert.Equal(0, _tracking.LiveAllocationCount);
        Assert.Equal(DefaultBlocks, _tracking.TotalAllocationCount);
    }

    [Fact]
    public void NullAllocator_OwnHeapReleased()
    {
        TrackingAllocator ownHeap = new(new HeapAllocator(), "Own heap");
        var engine = AudioEngine.CreateCore(null, Options() with { Allocator = null }, ownHeap);
        Assert.Equal(DefaultBlocks, ownHeap.LiveAllocationCount);

        engine.Dispose();

        ownHeap.ThrowIfLeaks();
        Assert.Equal(DefaultBlocks, ownHeap.TotalAllocationCount);
        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    [Fact]
    public void GivenAllocator_UsedInsteadOfOwnHeap()
    {
        TrackingAllocator ownHeap = new(new HeapAllocator(), "Own heap");
        using (AudioEngine.CreateCore(null, Options(), ownHeap))
        {
            Assert.Equal(DefaultBlocks, _tracking.LiveAllocationCount);
        }

        Assert.Equal(0, ownHeap.TotalAllocationCount);
    }

    [Fact]
    public void NullAllocator_PublicCreate_Works()
    {
        var engine = AudioEngine.Create(null, Options() with { Allocator = null });

        Assert.Equal(new AudioFormat(48_000, 2), engine.OutputFormat);
        engine.Dispose();
        _ = Assert.Throws<ObjectDisposedException>(() => engine.OutputFormat);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    public void Create_FailsPartWay_FreesEarlierAllocations(int failAfter, bool defaultSetup)
    {
        // Three effects on two buses, each with a native block, or the limiter of the default setup. They come behind the
        // buses and before the mixer's block.
        var custom = AudioEffectSettings.Custom("echo");
        AudioMixerSetup setup = new() { Buses = [new() { Name = "music", Effects = [custom, default, custom] }, new() { Name = "ui", Effects = [custom] }] };
        FailingAllocator failing = new(_tracking) { FailAfter = failAfter };
        AudioEngineOptions options = Options() with { Allocator = failing, Setup = defaultSetup ? AudioMixerSetup.Default : setup };
        Func<AudioEffectSettings, BusEffect?>? effects = defaultSetup ? null : MakeEffect;

        _ = Assert.Throws<InsufficientMemoryException>(() => AudioEngine.CreateCore(null, options, null, effects));

        Assert.Equal(failAfter, failing.Allocations);
        Assert.Equal(failAfter, _tracking.TotalAllocationCount);
        _tracking.ThrowIfLeaks();

        // The allocator works again, and so does the next Create.
        using var engine = AudioEngine.CreateCore(null, options, null, effects);
        Assert.Equal(defaultSetup ? DefaultBlocks : EngineBlocks + 3, _tracking.LiveAllocationCount);

        TestEffect? MakeEffect(AudioEffectSettings settings) =>
            settings.Kind == AudioEffectKind.Custom ? new(allocator: failing) : null;
    }

    [Fact]
    public void Create_EffectCantBeConfigured_IsDisposed()
    {
        // The effect was made for another kind than its slot's, whose settings it can't read.
        AudioMixerSetup setup = new() { Buses = [new() { Name = "music", Effects = [AudioEffectSettings.Custom("echo")] }] };

        _ = Assert.Throws<InvalidOperationException>(
            () => AudioEngine.CreateCore(null, Options() with { Setup = setup }, null, _ => new TestEffect(allocator: _tracking) { ReadsAFilter = true }));

        Assert.Equal(EngineBlocks, _tracking.TotalAllocationCount);
        _tracking.ThrowIfLeaks();
    }

    [Fact]
    public void DefaultSetup_LimitsTheMaster()
    {
        // The voices play the same noise, so 32 of them are up to 32 times as loud as it is. The highest level is -1 dBFS.
        float[] noise = BiquadEffectTests.Noise(blocks: 8);

        float[] loud = Render(noise, 32);
        float[] quiet = [.. noise.Select(sample => sample / 2f)];

        Assert.InRange(loud.Max(Math.Abs), 0.8912f, 0.8913f);
        Assert.Equal([.. new float[96], .. quiet[..^96]], Render(quiet, 1));

        float[] Render(float[] samples, int voices)
        {
            using var engine = AudioEngine.Create(null, Options());
            using var clip = AudioClip.Create(samples, new AudioFormat(48_000, 2), _tracking);
            for (int i = 0; i < voices; i++)
            {
                _ = engine.Play(clip, new AudioPlayOptions());
            }

            engine.Update();
            float[] output = new float[samples.Length];
            engine.Mixer.Render(output);
            return output;
        }
    }

    [Fact]
    public void Create_DisposedLogger_ThrowsBeforeAllocating()
    {
        Logger disposed = new(new LoggerOptions { Sinks = [] });
        disposed.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(
            () => AudioEngine.Create(null, Options() with { Logger = disposed }));

        Assert.Equal(typeof(Logger).FullName, e.ObjectName);
        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    [Fact]
    public void Create_LoggerWithNoRoomForACategory_ThrowsBeforeAllocating()
    {
        using Logger full = new(new LoggerOptions { Sinks = [] });
        for (int i = 0; i < 1_024; i++)
        {
            _ = full.CreateCategory($"Other.{i}");
        }

        _ = Assert.Throws<InvalidOperationException>(() => AudioEngine.Create(null, Options() with { Logger = full }));

        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    [Theory]
    [InlineData(1, 1, 1, 256, 128, 4, 10)]
    [InlineData(32, 4, 2, 512, 128, 16, 72)]
    [InlineData(33, 5, 3, 1024, 256, 32, 74)]
    [InlineData(64, 8, 32, 4096, 256, 32, 144)]
    [InlineData(100, 3, 255, 8192, 512, 16, 225)]
    [InlineData(1024, 64, 256, 65_536, 4096, 256, 2304)]
    public void Create_SizesRingsAndTables_FromOptions(
        int maxVoices, int maxStreams, int maxScopes, int commandCapacity, int eventCapacity, int streamEventCapacity, int sources)
    {
        AudioEngineOptions options = Options() with
        {
            MaxVoices = maxVoices,
            MaxStreams = maxStreams,
            MaxScopes = maxScopes,
            CommandCapacity = commandCapacity,
        };

        using var engine = AudioEngine.Create(null, options);

        Assert.Equal(commandCapacity, engine.CommandRingCapacity);
        Assert.Equal(commandCapacity, engine.StagingCapacity);
        Assert.Equal(eventCapacity, engine.EventRingCapacity);
        Assert.Equal(streamEventCapacity, engine.StreamEventRingCapacity);
        Assert.Equal((4 * maxVoices) + 64, engine.EventRoom);
        Assert.Equal(maxVoices, engine.VoiceSlots);
        Assert.Equal(sources, engine.Sources.Places);
        Assert.Equal(maxScopes, engine.ScopeSlots);
        nuint[] expectedBlocks =
        [
            (nuint)(commandCapacity * CommandBytes), (nuint)(commandCapacity * CommandBytes), (nuint)(eventCapacity * EventEntryBytes),
            (nuint)(maxVoices * VoiceReportBytes), BusBytes(5), LimiterBytes, MixerBytes(maxVoices),
        ];
        Assert.Equal(expectedBlocks.Order(), _tracking.GetLiveAllocations().Select(b => b.ByteCount).Order());
    }

    [Theory]
    [MemberData(nameof(MembersButDispose))]
    public void Members_AfterDispose_Throw(string member)
    {
        var engine = AudioEngine.Create(new CountingBackend(), Options());
        engine.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => Call(engine, member));

        Assert.Equal(typeof(AudioEngine).FullName, e.ObjectName);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_OtherThread_Throw(string member)
    {
        CountingBackend backend = new();
        using (var engine = AudioEngine.Create(backend, Options() with { SampleRate = 44_100 }))
        {
            Exception? failure = RunOnOtherThread(() => Call(engine, member));

            WrongThreadException e = Assert.IsType<WrongThreadException>(failure);
            Assert.Equal($"AudioEngine.{ApiName(member)}", e.ApiName);
            Assert.Equal(Environment.CurrentManagedThreadId, e.ExpectedThreadId);

            // Nothing changed, Dispose included: the engine still works on its own thread and holds its memory.
            Assert.Same(backend, engine.Backend);
            Assert.Equal(new AudioFormat(44_100, 2), engine.OutputFormat);
            Assert.Equal(DefaultBlocks, _tracking.LiveAllocationCount);
        }

        Assert.Equal(0, backend.DisposeCount);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Dispose_OtherThreadAfterDispose_ThreadCheckWins(string member)
    {
        var engine = AudioEngine.Create(null, Options());
        engine.Dispose();

        Exception? failure = RunOnOtherThread(() => Call(engine, member));

        WrongThreadException e = Assert.IsType<WrongThreadException>(failure);
        Assert.Equal($"AudioEngine.{ApiName(member)}", e.ApiName);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_WhileAnEffectIsMade_Throw(string member)
    {
        // Called by the factory, then by Prepare; each time from another thread as well, where the thread check comes first.
        List<Exception?> thrown = [];
        using var engine = AudioEngine.Create(null, Options());
        Dictionary<string, Func<IAudioEffect>> factories = new()
        {
            ["echo"] = () =>
            {
                CallTwice();
                return new GameEffect("echo", []) { InPrepare = CallTwice };
            },
        };

        Assert.True(engine.ApplySetup(SetBusEffectTests.Music(AudioEffectSettings.Custom("echo")), factories).IsSuccess);

        string expected = $"AudioEngine.{ApiName(member)} was called by a factory or an effect's Prepare, but a custom effect can't call the engine that is making it.";
        Assert.Equal(4, thrown.Count);
        Assert.Equal(expected, Assert.IsType<InvalidOperationException>(thrown[0]).Message);
        _ = Assert.IsType<WrongThreadException>(thrown[1]);
        Assert.Equal(expected, Assert.IsType<InvalidOperationException>(thrown[2]).Message);
        _ = Assert.IsType<WrongThreadException>(thrown[3]);
        engine.Update();

        void CallTwice()
        {
            thrown.Add(Record.Exception(() => Call(engine, member)));
            thrown.Add(RunOnOtherThread(() => Call(engine, member)));
        }
    }

    [Fact]
    public void Interface_MatchesNoteMembers()
    {
        Type type = typeof(IAudioEngine);

        Assert.True(type.IsInterface);
        Assert.True(type.IsPublic);
        Assert.Equal("BrutalEngine.Audio", type.Namespace);
        Assert.Equal([typeof(IDisposable)], type.GetInterfaces());
        Assert.Equal([.. _noteMembers.Order(StringComparer.Ordinal)], Signatures.DeclaredMembers(type));

        // No member has a default body, so an engine that forgets one doesn't compile.
        Assert.All(type.GetMethods(), m => Assert.True(m.IsAbstract, m.Name));
        Assert.True(typeof(IAudioEngine).IsAssignableFrom(typeof(AudioEngine)));
    }

    // "Stop(at)" is the row of Stop's second overload, and "Play(stream)" the one of Play's.
    private static string ApiName(string member) => member.Split('(')[0];

    // Calls with arguments the member rejects, so the rows also show that the thread and disposal checks come first.
    private static void Call(IAudioEngine engine, string member)
    {
        switch (member)
        {
            case "Backend":
                _ = ((AudioEngine)engine).Backend;
                break;
            case "OutputFormat":
                _ = engine.OutputFormat;
                break;
            case "Time":
                _ = engine.Time;
                break;
            case "Master":
                _ = engine.Master;
                break;
            case "Update":
                engine.Update();
                break;
            case "Play":
                _ = engine.Play((AudioClip)null!, default);
                break;
            case "Play(stream)":
                _ = engine.Play((IAudioStreamSource)null!, default);
                break;
            case "OpenStream":
                _ = engine.OpenStream(null!);
                break;
            case "Stop":
                _ = engine.Stop(default);
                break;
            case "Stop(at)":
                _ = engine.Stop(default, default, float.NaN);
                break;
            case "SetPaused":
                _ = engine.SetPaused(default, true);
                break;
            case "SetVolume":
                _ = engine.SetVolume(default, float.NaN);
                break;
            case "SetPitch":
                _ = engine.SetPitch(default, float.NaN);
                break;
            case "SetPan":
                _ = engine.SetPan(default, float.NaN);
                break;
            case "SetPosition":
                _ = engine.SetPosition(default, default);
                break;
            case "IsPlaying":
                _ = engine.IsPlaying(default);
                break;
            case "GetState":
                _ = engine.GetState(default);
                break;
            case "GetBus":
                _ = engine.GetBus(null!);
                break;
            case "TryGetBus":
                _ = engine.TryGetBus(null!, out _);
                break;
            case "SetBusEffect":
                _ = engine.SetBusEffect(default, -1, AudioEffectSettings.LowPass(default));
                break;
            case "ApplySetup":
                _ = engine.ApplySetup(null!, null);
                break;
            case "Setup":
                _ = engine.Setup;
                break;
            case "Events":
                _ = engine.Events;
                break;
            case "Dispose":
                engine.Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "No such member.");
        }
    }

    private static Exception? RunOnOtherThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        return failure;
    }

    // At 48,000 Hz: a delay line of 48 stereo float frames, and a peak for each of them and for the frame that comes in.
    private static nuint LimiterBytes => ((48 * 2) + 49) * sizeof(float);

    // Two blocks of 256 stereo float frames, 9,000 more for a stream's own, then a record for each voice and each fade slot.
    private static nuint MixerBytes(int maxVoices) => (nuint)((((2 * 256) + 9_000) * 2 * sizeof(float)) + ((maxVoices + Math.Max(8, maxVoices / 4)) * Unsafe.SizeOf<MixVoice>()));

    // For each bus a block of 256 stereo float frames, a record and its place in the order.
    private static nuint BusBytes(int buses) => (nuint)(buses * ((256 * 2 * sizeof(float)) + Unsafe.SizeOf<MixBus>() + sizeof(int)));

    private AudioEngineOptions Options() => new() { Logger = _logger, Allocator = _tracking };
}
