using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Models;
using OpenScanner.Server.Trunking;
using Xunit;

namespace OpenScanner.Tests.Trunking;

public class TrunkFollowerTests
{
    private const double Centre = 500.5;
    private readonly FakeTimeProvider _time = new();
    private readonly ConcurrentDictionary<double, int> _heard = new();
    private readonly List<int> _closed = [];

    private TrunkFollower Follow(string? talkgroups = null, bool key = false, params Channel[] others)
    {
        var system = new Channel
        {
            Frequency = 500.25, Mode = "P25", AlphaTag = "County", P25Trunking = true, P25Talkgroups = talkgroups,
            EncryptionKeys = key ? [new ChannelKey()] : null,
        };
        // Never started, so no decoder runs and the pipelines stay inactive.
        var follower = new TrunkFollower(system, Centre, [system, .. others], _heard,
            c => new ChannelPipeline(c, TrunkWindow.SampleRate, 48000, Centre, null, NullLogger.Instance, NullLoggerFactory.Instance),
            c => _closed.Add(c.Talkgroup), _time);
        follower.OnControlLine("  Channel Identifier [2] BW [5] Transmit Offset [21E0]");
        follower.OnControlLine("  Channel Spacing [032] Base Frequency [05F5E100] [500000000]");
        follower.OnControlLine("  Channel Identifier [3] Channel Type [3] Transmit Offset [21E0]");
        follower.OnControlLine("  Channel Spacing [064] Base Frequency [05F5E100] [500000000]");
        return follower;
    }

    private static void Announce(TrunkFollower follower, int talkgroup, int channel = 0x20A0, string? service = null) =>
        follower.OnControlLine(service == null
            ? $"  Channel 1 [{channel:X4}] Group 1 [{talkgroup}][{talkgroup:X4}]"
            : $"  SVC [{service}] CHAN [{channel:X4}] Group [{talkgroup}] Source [9]");

    private static int[] Talkgroups(TrunkFollower follower)
    {
        follower.Update();
        return [.. follower.Calls.Select(c => c.Talkgroup)];
    }

    [Fact]
    public void KeepsACallWhileItIsRepeated()
    {
        using var follower = Follow();
        Announce(follower, 5, service: "00");
        var call = Assert.Single(follower.Update());
        Assert.Equal((5, 9, 501.0), (call.Talkgroup, call.Source, call.Channel.Frequency));
        for (int i = 0; i < 5; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(3));
            Announce(follower, 5);
            Assert.Empty(follower.Update());
            Assert.Same(call, Assert.Single(follower.Calls));
        }
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(Talkgroups(follower));
        Assert.Equal([5], _closed);
        Assert.Equal(1, _heard[501.0]);
    }

    [Fact]
    public void ReplacesACallWhenItsFrequencyIsReused()
    {
        using var follower = Follow();
        Announce(follower, 5);
        Assert.Equal([5], Talkgroups(follower));
        Announce(follower, 6);
        Assert.Equal([6], Talkgroups(follower));
        Assert.Equal([5], _closed);
    }

    [Fact]
    public void DoesNotFollowEncryptedCallsWithoutAKey()
    {
        using var follower = Follow();
        Announce(follower, 5, service: "40");
        Announce(follower, 5); // repeats don't mention it
        Assert.Empty(Talkgroups(follower));
        Announce(follower, 5, service: "00");
        Assert.Equal([5], Talkgroups(follower));

        using var keyed = Follow(key: true);
        Announce(keyed, 5, service: "40");
        Assert.Equal([5], Talkgroups(keyed));
    }

    [Fact]
    public void DropsACallWhoseVoiceIsEncrypted()
    {
        using var follower = Follow();
        Announce(follower, 5);
        var call = Assert.Single(follower.Update());
        _time.Advance(TimeSpan.FromSeconds(2));
        follower.OnEncrypted(call.Channel);
        Announce(follower, 5);
        Assert.Empty(Talkgroups(follower));
    }

    [Fact]
    public void DoesNotRecordAnotherCallsVoice()
    {
        using var follower = Follow();
        Announce(follower, 5);
        var call = Assert.Single(follower.Update());
        Assert.Equal((7, 5), follower.Identify(call.Channel, 7, 5));
        Assert.Equal((7, 5), follower.Identify(call.Channel, null, null));
        Assert.Null(follower.Identify(call.Channel, 8, 6)); // the end of the one before
        Assert.Equal([5], Talkgroups(follower));
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(follower.Identify(call.Channel, 8, 6)); // the one after
        Assert.Empty(Talkgroups(follower));
    }

    [Fact]
    public void Phase2WaitsForTheSystemIds()
    {
        using var follower = Follow();
        Announce(follower, 5, 0x30A0);
        Announce(follower, 6, 0x30A1);
        Assert.Empty(Talkgroups(follower));

        follower.OnControlLine("  WACN [BEE00] SYSID [2D1] NAC [2D4]");
        Announce(follower, 5, 0x30A0);
        Announce(follower, 6, 0x30A1);
        follower.Update();
        Assert.Equal([1, 2], follower.Calls.Select(c => c.Channel.P25Slot!.Value));
        Assert.All(follower.Calls, c => Assert.Equal((2, "BEE00", "2D1", "2D4"), (c.Channel.P25Phase, c.Channel.P25Wacn, c.Channel.P25SystemId, c.Channel.Tone)));
        // The same frequency, yet told apart by everything that is kept by frequency.
        Assert.Equal(2, follower.Calls.Select(c => c.Channel.Frequency).Distinct().Count());
        Assert.All(follower.Calls, c => Assert.Equal(501.0, c.Channel.Frequency, 6));
    }

    [Fact]
    public void CountsWhatItCannotFollow()
    {
        using var follower = Follow();
        Announce(follower, 5, 0x2FA0); // 525 MHz
        Announce(follower, 5, 0x2FA0);
        for (int i = 0; i <= TrunkFollower.MaxCalls; i++) Announce(follower, 10 + i, 0x2080 + i);
        follower.Update();
        var state = follower.GetState(_ => null!);
        Assert.Equal((TrunkFollower.MaxCalls, 2), (state.Followed, state.Missed));
        Assert.Equal([525.0], state.OutsideFrequencies);
        Assert.Equal(TrunkFollower.MaxCalls, follower.Calls.Length);
    }

    [Fact]
    public void LeavesOtherTalkgroupsAndOtherChannelsAlone()
    {
        using var follower = Follow("5, 6", key: false, new Channel { Frequency = 501.0, Mode = "P25" });
        Announce(follower, 7, 0x2080);
        Announce(follower, 5, 0x20A0); // has a channel of its own
        Announce(follower, 6, 0x2081);
        Assert.Equal([6], Talkgroups(follower));
    }
}
