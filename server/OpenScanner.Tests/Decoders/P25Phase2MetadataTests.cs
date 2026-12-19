using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Decoders;

/// <summary>dsd-fme's Phase 2 output (as p25p2_xcch.c, p25p2_vpdu.c and p25p2_frame.c print it) through the parser.</summary>
public class P25Phase2MetadataTests
{
    private const string Voice1 = "12:55:27        P25p2 LCH 0  4V 1", End1 = "12:55:27        P25p2 LCH 0  2V";
    private const string Aes = " VCH 0 - ALG ID: 0x84 KEY ID: 0x0012 MI: 0x1234567800000000 ESSB";

    private readonly List<(int? Src, int? Tgt, string? Tone)> _activity = [];
    private readonly List<string> _encrypted = [];

    private P25 Create(int? slot = null, params ChannelKey[] keys)
    {
        var p25 = new P25(NullLogger<P25>.Instance);
        p25.Bind(new Channel { Mode = "P25", P25Phase = 2, P25Slot = slot, EncryptionKeys = [.. keys] });
        p25.OnActivity += (s, t, tone) => _activity.Add((s, t, tone));
        p25.OnEncrypted += _encrypted.Add;
        return p25;
    }

    private static void Feed(P25 p25, params string[] lines)
    {
        foreach (var line in lines) p25.ParseLine(line);
    }

    [Theory]
    [InlineData(" MAC_PTT \u001b[32m", " VCH 0 - TG 1201 SRC 4001 ", 4001, 1201, null)]
    [InlineData(" MAC_ACTIVE \u001b[33m", " VCH 0 - TG: 1201; SRC: 4001;  Group Voice - Abbreviated ", 4001, 1201, null)]
    [InlineData(" MAC_ACTIVE ", " VCH 0 - TG: 1201; SRC: 0;  Emergency Group Voice - Abbreviated ", null, 1201, "EMRG")]
    [InlineData(" MAC_ACTIVE ", " VCH 0 - TGT: 4002; SRC 4001;  Unit to Unit Voice", 4001, 4002, null)]
    [InlineData(" MAC_ACTIVE ", " VCH 0 - Super Group 65000 SRC 4001 MFID90 Group Regroup Voice", 4001, 65000, null)]
    public void CallLines_RaiseActivity(string message, string contents, int? src, int tgt, string? tone)
    {
        Feed(Create(), "12:55:27        P25p2 SACCH " + message, contents);
        Assert.Equal([(src, tgt, tone)], _activity);
    }

    [Theory]
    [InlineData("MAC_END_PTT")]
    [InlineData("MAC_IDLE")]
    [InlineData("MAC_HANGTIME")]
    [InlineData("MAC_SIGNAL")]
    public void MessagesOutsideACall_RaiseNothing(string message)
    {
        Feed(Create(), $"12:55:27        P25p2 LCH 0  {message} ", " VCH 0 - TG: 1201; SRC: 4001;  Emergency Group Voice - Abbreviated ");
        Assert.Empty(_activity);
    }

    [Fact]
    public void OtherSlot_IsIgnored()
    {
        Feed(Create(slot: 2), Voice1, "12:55:27        P25p2 SACCH  MAC_ACTIVE ", " VCH 0 - TG: 1201; SRC: 4001;  Group Voice", Aes);
        Assert.Empty(_activity);
        Assert.Empty(_encrypted);
    }

    [Fact]
    public void EncryptedCall_IsMutedAndReported_UntilAClearOneFollows()
    {
        var p25 = Create();
        // At the start of a call the algorithm is on a line without a slot number.
        Feed(p25, "12:55:27        P25p2 LCH 0  MAC_PTT ", " VCH 0 - TG 1201 SRC 4001 ",
            "         ALG ID: 0x84 KEY ID: 0x0012 MI: 0x1234567800000000 MPTT");
        _activity.Clear();
        Feed(p25, Voice1, End1, Aes);
        Assert.True(p25.AudioMuted);
        Assert.Empty(_activity);
        Assert.Contains("AES-256, key ID 12", _encrypted);

        Feed(p25, "12:55:27        P25p2 LCH 0  MAC_PTT ", " VCH 0 - TG 1201 SRC 4002 ", Voice1);
        Assert.False(p25.AudioMuted);
        Assert.Contains((4002, 1201, null), _activity);
    }

    /// <summary>If the end of an encrypted call was missed, frames without an algorithm show that the next is clear.</summary>
    [Fact]
    public void EncryptedCall_IsForgottenAfterClearFrames()
    {
        var p25 = Create();
        Feed(p25, Voice1, End1, Aes, Voice1, End1);
        Assert.True(p25.AudioMuted); // one damaged frame isn't enough
        for (int i = 0; i < 4; i++) Feed(p25, Voice1, End1);
        Assert.False(p25.AudioMuted);
    }

    [Fact]
    public void ClearCallInOtherSlot_IsNotMuted()
    {
        var p25 = Create();
        Feed(p25, Voice1, End1, Aes, "12:55:27        P25p2 LCH 1  4V 1", Voice1);
        Assert.False(p25.AudioMuted);
    }

    [Fact]
    public void EncryptedCallWithItsKey_Plays()
    {
        var p25 = Create(null, new ChannelKey { Type = "aes256", KeyId = 0x12, Secret = new string('A', 64) });
        Feed(p25, Voice1, End1, Aes, Voice1);
        Assert.False(p25.AudioMuted);
        Assert.Empty(_encrypted);
    }

    [Fact]
    public void EncryptedEmergency_AlertsOnce()
    {
        const string header = "12:55:27        P25p2 SACCH  MAC_ACTIVE ", call = " VCH 0 - TG: 1201; SRC: 4001;  Emergency Encrypted Group Voice";
        Feed(Create(), header, call, header, call);
        Assert.Equal([(4001, 1201, "EMRG")], _activity);
    }

    [Theory]
    [InlineData(null, "-f2 -V 3 -X BEE002D12D4")]
    [InlineData(2, "-f2 -V 2 -X BEE002D12D4")]
    public void CommandLine_SelectsPhase2SlotAndIds(int? slot, string expected)
    {
        var p25 = new P25(NullLogger<P25>.Instance) { InputSource = "cat -" };
        var command = p25.GetCommandLine(new Channel
        {
            Mode = "P25", P25Phase = 2, P25Slot = slot, P25Wacn = "BEE00", P25SystemId = "2D1", Tone = "2D4",
        });
        Assert.Contains(expected, command);
        Assert.Contains("-ar 8000 -ac 2", command);
    }

    [Fact]
    public void Diagnostics_CountControlMessageChecks()
    {
        var diagnostics = new ChannelDiagnostics(p25: true, phase2: true);
        foreach (var line in new[]
        {
            "12:55:27        P25p2 SACCH  MAC_ACTIVE ", "12:55:27        P25p2 LCH 0  MAC_IDLE ", Voice1,
            "12:55:27        P25p2 SACCH  R-S ERR Ss", "12:55:27        P25p2 SACCH  CRC12 ERR S", " VCH 0 - TG 1 SRC 2 ",
        }) diagnostics.Metadata(line);
        Assert.Equal((4, 2), (diagnostics.Quality!.Checks, diagnostics.Quality.Errors));
    }
}
