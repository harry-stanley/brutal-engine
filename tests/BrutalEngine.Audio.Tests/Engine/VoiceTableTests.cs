using System;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Engine;

/// <summary>Voices without a clip, as those of streams are, have their slots like any other.</summary>
public sealed class VoiceTableTests : IDisposable
{
    private readonly TrackingAllocator _memory = new(new HeapAllocator(), nameof(VoiceTableTests));
    private readonly VoiceTable _table;

    public VoiceTableTests() => _table = new VoiceTable(3, _memory);

    public void Dispose()
    {
        _table.Dispose();
        _memory.ThrowIfLeaks();
    }

    [Fact]
    public void FindCandidate_FindsVoicesWithoutAClip()
    {
        Assert.True(_table.FindCandidate(255).IsNull);
        Handle low = _table.Add(new VoiceEntry { Priority = 3 });
        Handle high = _table.Add(new VoiceEntry { Priority = 7 });

        Assert.Equal((low, low), (_table.FindCandidate(3), _table.FindCandidate(255)));
        Assert.True(_table.FindCandidate(2).IsNull);

        // The slot goes to another voice without a clip, and then the first one is another.
        Handle next = _table.Steal(low, new VoiceEntry { Priority = 9 });
        Assert.Equal(low.Index, next.Index);
        Assert.Equal(high, _table.FindCandidate(255));
    }

    [Fact]
    public void CollectFinished_EndsVoicesWithoutAClip()
    {
        EventList events = new(4);
        using NativeRing<AudioEventEntry> underruns = new(2, _memory);
        ManagedRing<StreamEventEntry> failures = new(2);
        Handle over = _table.Add(new VoiceEntry { Priority = 3 });
        Handle playing = _table.Add(new VoiceEntry { Priority = 7 });
        _table.Report(over, AudioVoiceState.Finished, AudioFinishReason.Failed, 500);

        _table.CollectFinished(events, underruns, failures, default);
        _table.CollectFinished(events, underruns, failures, default);
        events.Swap();

        AudioEvent finished = new(AudioEventKind.VoiceFinished, new AudioVoice(over), AudioFinishReason.Failed, new AudioTime(500), null);
        Assert.Equal([finished], events.Current.ToArray());
        Assert.Equal((1, false, true), (_table.LiveCount, _table.IsPlaying(over), _table.IsPlaying(playing)));

        // Its slot is free, and no candidate any more.
        Assert.Equal(playing, _table.FindCandidate(255));
    }
}
