using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

public class P25SettingsValidatorTests
{
    private static Channel Phase2(string? wacn = "BEE00", string? system = "2D1", string nac = "2D4", int? slot = null) =>
        new() { Mode = "P25", P25Phase = 2, P25Wacn = wacn, P25SystemId = system, Tone = nac, P25Slot = slot };

    [Theory]
    [InlineData("BEE00", "2D1", "2D4", "BEE002D12D4")]
    [InlineData(" 0xbee00", "1f", "NAC 2d4", "BEE0001F2D4")]
    [InlineData("1", "2", "3 NAC", "00001002003")]
    [InlineData(null, "", "a note", null)]
    public void AcceptsAllIdsOrNone(string? wacn, string? system, string nac, string? expected)
    {
        var channel = Phase2(wacn, system, nac);
        Assert.Null(P25SettingsValidator.Apply(channel));
        Assert.Equal(expected, P25SettingsValidator.ScramblerId(channel));
    }

    [Theory]
    [InlineData("BEE00", null, "2D4", null, "both")]
    [InlineData(null, "2D1", "2D4", null, "both")]
    [InlineData("BEE000", "2D1", "2D4", null, "WACN")]
    [InlineData("$(id)", "2D1", "2D4", null, "WACN")]
    [InlineData("0", "2D1", "2D4", null, "WACN")]
    [InlineData("BEE00", "FFF", "2D4", null, "system ID")]
    [InlineData("BEE00", "2D1", "", null, "NAC")]
    [InlineData("BEE00", "2D1", "100.0", null, "NAC")]
    [InlineData(null, null, "", 3, "slot")]
    public void RejectsWhatTheDecoderCannotUse(string? wacn, string? system, string nac, int? slot, string mentions) =>
        Assert.Contains(mentions, P25SettingsValidator.Apply(Phase2(wacn, system, nac, slot)));

    [Theory]
    [InlineData("P25", 1, null)]
    [InlineData("DMR", 2, null)]
    [InlineData("P25", 2, Channel.OnDm1701)]
    public void ClearsPhase2SettingsElsewhere(string mode, int phase, string? receiver)
    {
        var channel = Phase2(slot: 2);
        (channel.Mode, channel.P25Phase, channel.Receiver) = (mode, phase, receiver);
        Assert.Null(P25SettingsValidator.Apply(channel));
        Assert.Equal((null, null, null, null), (channel.P25Phase, channel.P25Slot, channel.P25Wacn, channel.P25SystemId));
    }

    [Fact]
    public void RejectsAnUnknownPhase() =>
        Assert.NotNull(P25SettingsValidator.Apply(new Channel { Mode = "P25", P25Phase = 3 }));

    [Theory]
    [InlineData(null, null)]
    [InlineData(" ", null)]
    [InlineData("100;200\n100  300", "100, 200, 300")]
    public void ATrunkedSystemKeepsItsTalkgroupsAndLearnsTheRest(string? typed, string? saved)
    {
        var channel = Phase2(slot: 2);
        (channel.P25Trunking, channel.P25Talkgroups) = (true, typed);
        Assert.Null(P25SettingsValidator.Apply(channel));
        Assert.Equal((2, null, null, null), (channel.P25Phase, channel.P25Slot, channel.P25Wacn, channel.P25SystemId));
        Assert.Equal((true, saved), (channel.P25Trunking, channel.P25Talkgroups));
    }

    [Theory]
    [InlineData("police")]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-5")]
    public void RejectsWhatIsNotATalkgroup(string typed) =>
        Assert.Contains("talkgroups", P25SettingsValidator.Apply(new Channel { Mode = "P25", P25Trunking = true, P25Talkgroups = typed }));

    [Theory]
    [InlineData("DMR", null)]
    [InlineData("P25", Channel.OnDm1701)]
    public void OnlyAnSdrFollowsP25Systems(string mode, string? receiver)
    {
        var channel = new Channel { Mode = mode, Receiver = receiver, P25Trunking = true, P25Talkgroups = "5" };
        Assert.Null(P25SettingsValidator.Apply(channel));
        Assert.Equal((false, null), (channel.P25Trunking, channel.P25Talkgroups));
    }
}
