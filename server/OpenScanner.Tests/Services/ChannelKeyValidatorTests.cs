using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests;

public class ChannelKeyValidatorTests
{
    private const string Aes128 = "00112233445566778899AABBCCDDEEFF";
    private const string Aes256 = Aes128 + Aes128;

    private static ChannelKey Key(string type, int id, string? key) => new() { Type = type, KeyId = id, Secret = key };
    private static Channel Ch(string mode, params ChannelKey[] keys) => new() { Mode = mode, EncryptionKeys = keys.ToList() };

    [Theory]
    [InlineData("P25", "adp", 0, "0123456789")]
    [InlineData("P25", "des", 0xFFFF, "0123456789ABCDEF")]
    [InlineData("P25", "aes128", 1, Aes128)]
    [InlineData("P25", "aes256", 1, Aes256)]
    [InlineData("DMR", "rc4", 0xFF, "0123456789")]
    [InlineData("DMR", "aes128", 1, Aes128)]
    [InlineData("DMR", "aes256", 1, Aes256)]
    [InlineData("DMR", "basic", 0, "255")]
    public void Accepts(string mode, string type, int id, string key) =>
        Assert.Null(ChannelKeyValidator.Apply(Ch(mode, Key(type, id, key)), null));

    [Theory]
    [InlineData("P25", "rc4", 1, "0123456789")]          // DMR type
    [InlineData("DMR", "des", 1, "0123456789ABCDEF")]    // P25 type
    [InlineData("P25", "nonsense", 1, "0123456789")]
    [InlineData("P25", "adp", 1, "012345678")]           // short
    [InlineData("P25", "adp", 1, "012345678G")]          // not hex
    [InlineData("P25", "adp", 1, "0000000000")]          // zero
    [InlineData("P25", "adp", 0x10000, "0123456789")]
    [InlineData("P25", "adp", -1, "0123456789")]
    [InlineData("DMR", "rc4", 0, "0123456789")]
    [InlineData("DMR", "rc4", 0x100, "0123456789")]
    [InlineData("DMR", "basic", 0, "0")]
    [InlineData("DMR", "basic", 0, "256")]
    [InlineData("P25", "adp", 1, null)]
    public void Rejects_WithoutEchoingTheKey(string mode, string type, int id, string? key)
    {
        var error = ChannelKeyValidator.Apply(Ch(mode, Key(type, id, key)), null);
        Assert.NotNull(error);
        if (key?.Length > 3) Assert.DoesNotContain(key, error);
    }

    [Fact]
    public void NormalizesSpacesAndCase()
    {
        var ch = Ch("P25", Key("DES", 1, "0123 4567 89ab cdef"));
        Assert.Null(ChannelKeyValidator.Apply(ch, null));
        Assert.Equal(("des", "0123456789ABCDEF"), (ch.EncryptionKeys![0].Type, ch.EncryptionKeys[0].Secret));
    }

    [Fact]
    public void RejectsDuplicateAndOverlappingIds_AndBasicWithOthers()
    {
        Assert.NotNull(ChannelKeyValidator.Apply(Ch("P25", Key("adp", 5, "0123456789"), Key("des", 5, "0123456789ABCDEF")), null));
        // An AES key's second half lands on ID + 0x101.
        Assert.NotNull(ChannelKeyValidator.Apply(Ch("P25", Key("aes128", 5, Aes128), Key("adp", 0x106, "0123456789")), null));
        Assert.Null(ChannelKeyValidator.Apply(Ch("P25", Key("adp", 5, "0123456789"), Key("adp", 0x106, "0123456789")), null));
        Assert.NotNull(ChannelKeyValidator.Apply(Ch("DMR", Key("basic", 0, "12"), Key("rc4", 1, "0123456789")), null));
    }

    [Fact]
    public void Merge_FollowsTheUpdateRules()
    {
        var stored = Ch("P25", Key("adp", 5, "0123456789"), Key("aes256", 6, Aes256));

        var missing = new Channel { Mode = "P25" };
        Assert.Null(ChannelKeyValidator.Apply(missing, stored));
        Assert.Equal(2, missing.EncryptionKeys!.Count);

        var blank = Ch("P25", Key("adp", 5, null));
        Assert.Null(ChannelKeyValidator.Apply(blank, stored));
        Assert.Equal("0123456789", Assert.Single(blank.EncryptionKeys!).Secret);

        // A different ID is a different key, so it has to be entered.
        Assert.NotNull(ChannelKeyValidator.Apply(Ch("P25", Key("adp", 7, null)), stored));

        var emptied = Ch("P25");
        Assert.Null(ChannelKeyValidator.Apply(emptied, stored));
        Assert.Null(emptied.EncryptionKeysJson);

        var analog = new Channel { Mode = "NFM" };
        Assert.Null(ChannelKeyValidator.Apply(analog, stored));
        Assert.Null(analog.EncryptionKeys);

        var dmr = new Channel { Mode = "DMR" };
        Assert.Null(ChannelKeyValidator.Apply(dmr, stored));
        Assert.Equal("aes256", Assert.Single(dmr.EncryptionKeys!).Type);
    }
}
