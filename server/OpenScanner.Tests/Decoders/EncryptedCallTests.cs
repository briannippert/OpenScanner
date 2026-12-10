using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests;

/// <summary>
/// Encrypted calls: how keys reach dsd-fme, that they stay out of the logs, and which calls count
/// as playable. Line formats are from dsd-fme's p25p1_hdu.c, p25p1_ldu2.c, p25_lcw.c, dmr_flco.c,
/// dmr_pi.c, dmr_le.c and dsd_import.c.
/// </summary>
public class EncryptedCallTests
{
    private const string Adp = "A1B2C3D4E5";
    private const string Aes256 = "00112233445566778899AABBCCDDEEFF0123456789ABCDEFFEDCBA9876543210";

    private static ChannelKey Key(string type, int id, string key) => new() { Type = type, KeyId = id, Secret = key };

    private sealed class Run
    {
        public readonly FakeTimeProvider Time = new();
        public readonly DSDBase Decoder;
        public readonly List<(int? Src, int? Tgt, string? Tone)> Activity = [];
        public readonly List<string> Encrypted = [];

        public Run(Channel channel)
        {
            Decoder = channel.Mode == "P25" ? new P25(NullLogger<P25>.Instance) : new DMR(NullLogger<DMR>.Instance);
            Decoder.Time = Time;
            Decoder.OnActivity += (s, t, tone) => Activity.Add((s, t, tone));
            Decoder.OnEncrypted += Encrypted.Add;
            Decoder.Bind(channel);
        }

        public Run Feed(params string[] lines)
        {
            foreach (var l in lines)
            {
                if (Decoder is P25 p) p.ParseLine(l); else ((DMR)Decoder).ParseLine(l);
                Time.Advance(TimeSpan.FromMilliseconds(60));
            }
            return this;
        }
    }

    private static Run P25Run(params ChannelKey[] keys) => new(new Channel { Mode = "P25", EncryptionKeys = [.. keys] });
    private static Run DmrRun(int? slot = null, int? tg = null, params ChannelKey[] keys) =>
        new(new Channel { Mode = "DMR", DmrSlot = slot, DmrTalkgroup = tg, EncryptionKeys = [.. keys] });

    // ---- Command line, environment, logs ----

    [Fact]
    public void KeyList_GoesThroughTheEnvironment_NotTheCommandLine()
    {
        var ch = new Channel { Frequency = 155, Mode = "P25", EncryptionKeys = [Key("adp", 0x12, Adp), Key("aes256", 0x13, Aes256)] };
        var cmd = new P25(NullLogger<P25>.Instance).GetCommandLine(ch);

        Assert.Contains("-K <(IFS=; echo $OPENSCANNER_KEYS)", cmd);
        Assert.DoesNotContain(Adp, cmd);
        Assert.DoesNotContain(Aes256[..16], cmd);
        var env = Assert.Single(DsdKeys.Environment(ch));
        Assert.Equal(
            "id,key1,key2,key3,key4\n12,A1B2C3D4E5\n13,0011223344556677,8899AABBCCDDEEFF,0123456789ABCDEF,FEDCBA9876543210",
            env.Value);
    }

    [Fact]
    public void BasicPrivacy_UsesTheKeyNumberOption()
    {
        var ch = new Channel { Frequency = 451, Mode = "DMR", EncryptionKeys = [Key("basic", 0, "77")] };
        Assert.Contains("-b $OPENSCANNER_BASIC_KEY", new DMR(NullLogger<DMR>.Instance).GetCommandLine(ch));
        Assert.Equal("77", Assert.Single(DsdKeys.Environment(ch)).Value);
    }

    [Theory]
    [InlineData("P25")]
    [InlineData("DMR")]
    public void NoKeys_NoKeyArguments(string mode)
    {
        var ch = new Channel { Frequency = 155, Mode = mode };
        Assert.Equal("", DsdKeys.Arguments(ch));
        Assert.Empty(DsdKeys.Environment(ch));
    }

    [Theory]
    [InlineData("Key [0012] [000000A1B2C3D4E5]", "[0012]")]
    [InlineData("Key [0013] [0011223344556677] [8899AABBCCDDEEFF] [0123456789ABCDEF] [FEDCBA9876543210]", "[0013]")]
    [InlineData(" HDU  ALG ID: 0xAA KEY ID: 0x0012 MI: 0x1122334455667788 Key: A1B2C3D4E5\u001b[0m\u001b[31m ENC", "KEY ID: 0x0012")]
    [InlineData(" \u001b[33mKey: 0011223344556677 8899AABBCCDDEEFF 0123456789ABCDEF FEDCBA9876543210\u001b[0m ", "")]
    [InlineData(" SLOT 1 TGT=100 SRC=1234 Group Encrypted Call \u001b[33mKey A1B2C3D4E5 \u001b[0m ", "TGT=100 SRC=1234")]
    [InlineData("RC4/DES Encryption Key Value set to 0xA1B2C3D4E5 ", "RC4/DES")]
    [InlineData("Hytera40/128/256 BP or AES128/256 Key = 0011223344556677 8899AABBCCDDEEFF 0123456789ABCDEF FEDCBA9876543210", "")]
    public void Redact_RemovesKeys_KeepsTheRest(string line, string kept)
    {
        // Without the channel, so the patterns are tested rather than the literal match behind them.
        var r = DsdKeys.Redact(line, null);
        Assert.DoesNotContain(Adp, r);
        foreach (var part in Aes256.Chunk(16)) Assert.DoesNotContain(new string(part), r);
        Assert.Contains(kept, r);
    }

    [Fact]
    public void Redact_BasicKeyNumber_AndUnknownFormats()
    {
        Assert.DoesNotContain("77", DsdKeys.Redact(" SLOT 1 TGT=100 SRC=1234 Group Encrypted Call Key 77 ", null));
        var ch = new Channel { Mode = "P25", EncryptionKeys = [Key("adp", 1, Adp)] };
        Assert.DoesNotContain(Adp, DsdKeys.Redact($"some new format <{Adp.ToLowerInvariant()}>".ToUpperInvariant(), ch));
    }

    [Theory]
    [InlineData(OffAirFixtures.P25)]
    [InlineData(OffAirFixtures.Dmr)]
    public void Redact_LeavesClearCallsAlone(string fixture) =>
        Assert.All(OffAirFixtures.ReadLog(fixture), l => Assert.Equal(l, DsdKeys.Redact(l, null)));

    // ---- P25 ----

    private const string P25Sync = "12:00:01 Sync: +P25p1 NAC/CC: 113;  LDU1  ";
    private const string P25Lcw = " Group Voice Channel User - Group 100 Source 1234";
    private static string P25Alg(string unit, string alg, int key) => $" {unit} ALG ID: 0x{alg} KEY ID: 0x{key:X4} MI: 0x1122334455667788 ENC";

    [Theory]
    [InlineData("AA", "adp", 0x12, true)]
    [InlineData("81", "des", 0x12, true)]
    [InlineData("89", "aes128", 0x12, true)]
    [InlineData("84", "aes256", 0x12, true)]
    [InlineData("84", "adp", 0x12, false)] // right ID, wrong type: dsd-fme would play noise
    [InlineData("84", "aes256", 0x13, false)]
    public void P25_PlaysOnlyWithTheRightTypeAndId(string alg, string type, int keyId, bool plays)
    {
        var r = P25Run(Key(type, keyId, "01")).Feed(P25Alg("HDU ", alg, 0x12), P25Sync, P25Lcw);

        Assert.Equal(plays, r.Activity.Any(a => a.Src == 1234));
        Assert.Equal(!plays, r.Decoder.AudioMuted);
        Assert.Equal(plays, r.Encrypted.Count == 0);
    }

    [Fact]
    public void P25_LabelNamesTheAlgorithmAndKeyId()
    {
        Assert.Equal("AES-256, key ID 12", P25Run().Feed(P25Alg("HDU ", "84", 0x12)).Encrypted[0]);
        Assert.Equal("Algorithm 9F, key ID 1", P25Run().Feed(P25Alg("LDU2", "9F", 1)).Encrypted[0]);
    }

    [Fact]
    public void P25_TerminatorsAfterAnEncryptedCall_AreNotActivity_ButAClearCallIs()
    {
        var r = P25Run().Feed(P25Alg("HDU ", "84", 1), "12:00:02 Sync: +P25p1 NAC/CC: 113;  TDU");
        Assert.Empty(r.Activity);

        r.Feed(" HDU  ALG ID: 0x80 KEY ID: 0x0000 MI: 0x0000000000000000", P25Lcw);
        Assert.Contains(r.Activity, a => a.Src == 1234);
        Assert.False(r.Decoder.AudioMuted);
    }

    [Fact]
    public void P25_EncryptedStateExpires()
    {
        var r = P25Run().Feed(P25Alg("HDU ", "84", 1));
        r.Time.Advance(TimeSpan.FromSeconds(3));
        Assert.False(r.Decoder.AudioMuted);
        Assert.NotEmpty(r.Feed(P25Sync).Activity);
    }

    /// <summary>Joined late: the link control says encrypted before any frame says how.</summary>
    [Fact]
    public void P25_LateEntry_WaitsForTheAlgorithm()
    {
        var r = P25Run(Key("aes256", 1, "01")).Feed(" Encrypted" + P25Lcw);
        Assert.Empty(r.Activity);
        Assert.Empty(r.Encrypted);

        r.Feed(P25Alg("LDU2", "84", 1), P25Lcw);
        Assert.Contains(r.Activity, a => a.Src == 1234);
        Assert.Empty(r.Encrypted);
    }

    [Fact]
    public void EncryptedEmergency_AlertsOncePerCall()
    {
        var lcw = " Emergency Encrypted" + P25Lcw;
        var p25 = P25Run().Feed(lcw, lcw, lcw);
        Assert.Equal((1234, 100, "EMRG"), Assert.Single(p25.Activity));
        Assert.NotEmpty(p25.Encrypted);

        var lc = " SLOT 1 TGT=100 SRC=1234 Group Emergency Encrypted Call ";
        var dmr = DmrRun().Feed(lc, lc, lc);
        Assert.Equal((1234, 100, "EMRG"), Assert.Single(dmr.Activity));
        Assert.NotEmpty(dmr.Encrypted);
    }

    // ---- DMR ----

    private static string Voice(int slot) => slot == 1
        ? "12:00:01 Sync: +DMR  [SLOT1]  slot2  | Color Code=01 | VC2 "
        : "12:00:01 Sync: +DMR   slot1  [SLOT2] | Color Code=01 | VC3 ";
    private static string Lc(int slot, bool encrypted, int tg = 100) =>
        $" SLOT {slot} TGT={tg} SRC=1234 Group {(encrypted ? "Encrypted " : "")}Call ";

    [Theory]
    [InlineData("PI H- ALG ID: 21; KEY ID: 05; MI(32): 11223344; DMRA RC4;", "rc4", true)]
    [InlineData("PI H- ALG ID: 01; KEY ID: 05; MI(32): 11223344; DMRA Compatible RC4;", "rc4", true)]
    [InlineData("PI C- ALG ID: 24; KEY ID: 05; MI(128): 11", "aes128", true)]
    [InlineData("LE SB ALG ID: 25; KEY ID: 05; AES256;", "aes256", true)]
    [InlineData("LE SB ALG ID: 25; KEY ID: 05; AES256;", "rc4", false)]
    [InlineData("LE SB ALG ID: 25; KEY ID: 06; AES256;", "aes256", false)]
    [InlineData("PI H- ALG ID: 05; KEY ID: 05; MI(40): 1122334455;", "aes256", false)] // Hytera's own numbering
    public void Dmr_PlaysOnlyWithTheRightTypeAndId(string alg, string type, bool plays)
    {
        var r = DmrRun(keys: Key(type, 5, "01")).Feed(Lc(1, true), " Slot 1 DMR " + alg, Voice(1), Lc(1, true));

        Assert.Equal(plays, r.Activity.Count > 0);
        Assert.Equal(!plays, r.Decoder.AudioMuted);
        Assert.Equal(plays, r.Encrypted.Count == 0);
    }

    [Fact]
    public void Dmr_NoAlgorithm_IsBasicPrivacy()
    {
        Assert.NotEmpty(DmrRun(keys: Key("basic", 0, "12")).Feed(Lc(1, true), Voice(1)).Activity);

        var r = DmrRun(keys: Key("rc4", 1, "01")).Feed(Lc(1, true), Voice(1));
        Assert.Empty(r.Encrypted); // the algorithm may still arrive
        for (int i = 0; i < 30; i++) r.Feed(Voice(1));
        Assert.Empty(r.Activity);
        Assert.Equal("Basic Privacy", r.Encrypted[^1]);
    }

    [Fact]
    public void Dmr_SlotsAreIndependent_AndPlayableVoiceIsNotMuted()
    {
        var r = DmrRun().Feed(Lc(1, true), Lc(2, false), Voice(1), Voice(2), Voice(1));
        Assert.NotEmpty(r.Activity);
        Assert.NotEmpty(r.Encrypted);
        Assert.False(r.Decoder.AudioMuted);
    }

    [Fact]
    public void Dmr_FilteredCallsAreNotReported()
    {
        Assert.Empty(DmrRun(slot: 2).Feed(Lc(1, true), Voice(1)).Encrypted);
        Assert.Empty(DmrRun(tg: 200).Feed(Lc(1, true, tg: 100), Voice(1)).Encrypted);
    }

    /// <summary>The terminator repeats the call's LC, which must not carry into the next call.</summary>
    [Fact]
    public void Dmr_NextCallStartsFresh()
    {
        var tlc = "12:00:01 Sync: +DMR  [slot1]  slot2  | Color Code=01 | TLC ";
        var r = DmrRun().Feed(Lc(1, true), Voice(1), tlc, Lc(1, true));
        Assert.Empty(r.Activity);
        Assert.NotEmpty(r.Feed(Voice(1), Lc(1, false)).Activity);
        Assert.False(r.Decoder.AudioMuted);
    }

    /// <summary>dsd-fme can print a slot's algorithm without a line break before the next sync.</summary>
    [Fact]
    public void Dmr_AlgorithmAndOtherSlotsSyncOnOneLine()
    {
        var r = DmrRun(slot: 2).Feed(" Slot 1 DMR PI C- ALG ID: 21; KEY ID: 05; MI(32): 11223344; RC4;" + Voice(2));
        Assert.Single(r.Activity);
        Assert.Empty(r.Encrypted);
    }
}
