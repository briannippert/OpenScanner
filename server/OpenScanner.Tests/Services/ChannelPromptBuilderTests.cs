using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

/// <summary>
/// The per-channel Whisper prompt: the channel's named units and most-geocoded streets, spelled
/// as spoken, cached for an hour; a user's Transcription:Prompt still wins.
/// </summary>
public class ChannelPromptBuilderTests
{
    private const string Closing = "Copy, received, 10-4. Adam, Boy, Charles, David, Edward, Frank, Mary, Nora, Ocean, Paul, Robert, Sam.";

    private readonly Mock<IDatabase> _db = new();

    private static RadioAlias Alias(string name, int value = 1, string kind = "SRC", string tag = "Salem Fire", double freq = 155.8875) =>
        new() { Kind = kind, Value = value, Name = name, AlphaTag = tag, Frequency = freq };

    private static AddressCount Addr(string address, int count) => new() { Address = address, Count = count };

    // ---- Street spelling ----

    [Theory]
    [InlineData("S BROADWAY", "South Broadway")]
    [InlineData("LOWELL RD", "Lowell Road")]
    [InlineData("N MAIN ST", "North Main Street")]
    [InlineData("SHEPARD AVE", "Shepard Avenue")]
    [InlineData("ST. JOHNS PL", "St Johns Place")]
    [InlineData("BROADWAY", "Broadway")]
    [InlineData("N", "N")]          // a lone direction is a name, not "North"
    [InlineData("WAY", "Way")]
    public void Spoken_ExpandsDirectionsAndRoadTypes(string street, string expected) =>
        Assert.Equal(expected, ChannelPromptBuilder.Spoken(street));

    [Theory]
    [InlineData("16 SHEPARD AVE, SALEM, NH, 03079", "SHEPARD AVE")]
    [InlineData("12A Lowell Rd, Salem, NH, 03079", "LOWELL RD")]
    [InlineData("SHEPARD AVE, SALEM, NH", null)]        // no house number: not a numbered match
    [InlineData("SALEM, NH", null)]
    [InlineData("", null)]
    public void StreetOf_TakesTheStreetOfANumberedAddress(string address, string? expected) =>
        Assert.Equal(expected, ChannelPromptBuilder.StreetOf(address));

    [Fact]
    public void TopStreets_CountsByStreetAndKeepsTheMostFrequent()
    {
        var streets = ChannelPromptBuilder.TopStreets(new[]
        {
            Addr("1 LOWELL RD, SALEM, NH, 03079", 2),
            Addr("90 LOWELL RD, SALEM, NH, 03079", 2),     // same street, other house: 4 in all
            Addr("16 S BROADWAY, SALEM, NH, 03079", 3),
            Addr("5 MAIN ST, SALEM, NH, 03079", 1),
            Addr("2 ELM ST, SALEM, NH, 03079", 1),
            Addr("SALEM, NH", 50),                          // not a street
        }, top: 3);

        Assert.Equal(new[] { "Lowell Road", "South Broadway", "Elm Street" }, streets);
    }

    [Fact]
    public void TopStreets_StopsAt25()
    {
        var many = Enumerable.Range(1, 40).Select(i => Addr($"{i} STREET{i:D2} RD, SALEM, NH", 100 - i));
        var streets = ChannelPromptBuilder.TopStreets(many, ChannelPromptBuilder.StreetCount);
        Assert.Equal(25, streets.Count);
        Assert.Equal("Street01 Road", streets[0]);
    }

    // ---- Units ----

    [Fact]
    public void UnitNames_KeepsNamedSrcAliasesOfThisChannelOnly()
    {
        var names = ChannelPromptBuilder.UnitNames(new[]
        {
            Alias("Engine 1"),
            Alias("Car 3"),
            Alias("engine 1", value: 2),                    // same name twice
            Alias("Dispatch", value: 9),
            Alias("EVERYONE", value: 10),
            Alias("1201", value: 11),                       // a number is not a name
            Alias("Fireground", value: 3, kind: "TG"),      // talkgroup, not a unit
            Alias("Ladder 2", tag: "Salem PD"),              // another channel
            Alias("Rescue 1", freq: 154.43),                // same name, other frequency
        }, "Salem Fire", 155.8875);

        Assert.Equal(new[] { "Car 3", "Engine 1" }, names);
    }

    // ---- The prompt ----

    [Fact]
    public void Build_FollowsTheMeasuredLayout()
    {
        var prompt = ChannelPromptBuilder.Build("Salem Fire", "fire", new[] { "Car 3", "Engine 1" }, new[] { "Lowell Road", "South Broadway" });
        Assert.Equal($"Salem Fire dispatch. Fire radio. Car 3, Engine 1, Lowell Road, South Broadway. {Closing}", prompt);
    }

    [Fact]
    public void Build_LeavesOutWhatIsUnknown()
    {
        Assert.Equal($"Salem PD dispatch. Police radio. {Closing}", ChannelPromptBuilder.Build("Salem PD", "police", [], []));
        Assert.Equal($"Ops 2 dispatch. Main St. {Closing}", ChannelPromptBuilder.Build("Ops 2", null, [], ["Main St"]));
    }

    [Fact]
    public async Task GetPrompt_BuildsFromTheLast30DaysOfThisChannel()
    {
        var now = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
        _db.Setup(d => d.GetAliasesAsync()).ReturnsAsync(new[] { Alias("Engine 1"), Alias("Dispatch", 9) });
        _db.Setup(d => d.GetChannelStreetsAsync("Salem Fire", 155.8875, It.IsAny<string>()))
            .ReturnsAsync(new[] { Addr("16 S BROADWAY, SALEM, NH, 03079", 3) });
        var builder = new ChannelPromptBuilder(_db.Object, utcNow: () => now);

        var prompt = await builder.GetPromptAsync("Salem Fire", 155.8875, "Fire dispatch");

        Assert.Equal($"Salem Fire dispatch. Fire radio. Engine 1, South Broadway. {Closing}", prompt);
        _db.Verify(d => d.GetChannelStreetsAsync("Salem Fire", 155.8875, now.AddDays(-30).ToString("o")), Times.Once);
    }

    [Fact]
    public async Task GetPrompt_IsCachedPerChannelAndRebuiltHourly()
    {
        var now = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
        _db.Setup(d => d.GetAliasesAsync()).ReturnsAsync(Array.Empty<RadioAlias>());
        _db.Setup(d => d.GetChannelStreetsAsync(It.IsAny<string>(), It.IsAny<double>(), It.IsAny<string>()))
            .ReturnsAsync(new[] { Addr("1 LOWELL RD, SALEM, NH", 1) });
        var builder = new ChannelPromptBuilder(_db.Object, utcNow: () => now);

        await builder.GetPromptAsync("Salem Fire", 155.8875, null);
        now = now.AddMinutes(59);
        await builder.GetPromptAsync("Salem Fire", 155.8875, null);
        _db.Verify(d => d.GetChannelStreetsAsync("Salem Fire", 155.8875, It.IsAny<string>()), Times.Once);

        // Another channel is built separately.
        await builder.GetPromptAsync("Salem PD", 154.43, null);
        _db.Verify(d => d.GetChannelStreetsAsync("Salem PD", 154.43, It.IsAny<string>()), Times.Once);

        // A new street shows up after the hour.
        _db.Setup(d => d.GetChannelStreetsAsync("Salem Fire", 155.8875, It.IsAny<string>()))
            .ReturnsAsync(new[] { Addr("1 PELHAM RD, SALEM, NH", 1) });
        now = now.AddMinutes(2);
        var rebuilt = await builder.GetPromptAsync("Salem Fire", 155.8875, null);
        Assert.Contains("Pelham Road", rebuilt);
        _db.Verify(d => d.GetChannelStreetsAsync("Salem Fire", 155.8875, It.IsAny<string>()), Times.Exactly(2));
    }

    [Fact]
    public async Task GetPrompt_NullWithoutAChannelOrWhenTheDatabaseFails()
    {
        var builder = new ChannelPromptBuilder(_db.Object);
        Assert.Null(await builder.GetPromptAsync("", 155.8875, null));
        Assert.Null(await builder.GetPromptAsync(null, 155.8875, null));

        _db.Setup(d => d.GetAliasesAsync()).ThrowsAsync(new InvalidOperationException("database is locked"));
        Assert.Null(await builder.GetPromptAsync("Salem Fire", 155.8875, null));
    }

    // ---- In the transcription service ----

    private WhisperTranscriptionService CreateWhisper(string? configuredPrompt)
    {
        var settings = new Dictionary<string, string?> { ["Transcription:Prompt"] = configuredPrompt };
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var remote = new RemoteTranscriptionClient(Mock.Of<IHttpClientFactory>(), _db.Object, config, Mock.Of<ILogger<RemoteTranscriptionClient>>());
        return new WhisperTranscriptionService(_db.Object, Mock.Of<ILogger<WhisperTranscriptionService>>(), config, remote);
    }

    private static CallLog FireLog() => new() { Id = "tx1", AlphaTag = "Salem Fire", Frequency = 155.8875, Description = "Fire dispatch" };

    [Fact]
    public void RemotePrompt_UsesTheChannelPrompt()
    {
        _db.Setup(d => d.GetAliasesAsync()).ReturnsAsync(new[] { Alias("Engine 1") });
        _db.Setup(d => d.GetChannelStreetsAsync(It.IsAny<string>(), It.IsAny<double>(), It.IsAny<string>())).ReturnsAsync(Array.Empty<AddressCount>());
        using var service = CreateWhisper(null);

        Assert.Equal($"Salem Fire dispatch. Fire radio. Engine 1. {Closing}", service.ResolveRemotePrompt(FireLog()));
    }

    [Fact]
    public void RemotePrompt_KeepsTheUsersOverride()
    {
        using var service = CreateWhisper("My own prompt.");
        Assert.Equal("My own prompt.", service.ResolveRemotePrompt(FireLog()));
        _db.Verify(d => d.GetChannelStreetsAsync(It.IsAny<string>(), It.IsAny<double>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void RemotePrompt_FallsBackToTheBuiltInPromptWithoutAChannel()
    {
        using var service = CreateWhisper(null);
        var prompt = service.ResolveRemotePrompt(null);
        Assert.StartsWith("Dispatch, Unit 1, 10-4", prompt);
        Assert.Equal(prompt, service.ResolveRemotePrompt(new CallLog { Id = "x", AlphaTag = "" }));
    }
}
