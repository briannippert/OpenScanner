using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

public class IncidentGroupingTests
{
    private static readonly DateTime When = new(2026, 11, 12, 14, 0, 0, DateTimeKind.Utc);

    private static readonly GroupingCall At4278 = new("new", When.ToString("o"), null, null, "fire", "fire", null, null, 42.78, -71.23);

    private static IncidentCandidate C(string incident, double lat, double lon, double minutesFromWhen) => new()
    {
        TransmissionId = incident + "-tx", IncidentId = incident, Service = "fire", Lat = lat, Lon = lon,
        Timestamp = When.AddMinutes(minutesFromWhen).ToString("o"),
    };

    [Fact]
    public void DistanceMeters_IsAboutRight()
    {
        // 0.001 degrees of latitude is ~111 m.
        Assert.InRange(IncidentGrouping.DistanceMeters(42.78, -71.23, 42.781, -71.23), 109, 113);
        Assert.Equal(0, IncidentGrouping.DistanceMeters(42.78, -71.23, 42.78, -71.23), 6);
    }

    [Fact]
    public void Pick_MatchesNearbyCallWithinWindow()
    {
        Assert.Equal("inc", IncidentGrouping.Pick(new[] { C("inc", 42.7803, -71.2302, -10) }, At4278, When));
    }

    [Fact]
    public void Pick_IgnoresCallsTooFarOrTooLongAgo()
    {
        var candidates = new[]
        {
            C("far", 42.79, -71.23, -1),     // ~1.1 km away
            C("old", 42.78, -71.23, -16),    // outside 15 min
            C("later", 42.78, -71.23, 16),   // outside 15 min the other way
        };
        Assert.Null(IncidentGrouping.Pick(candidates, At4278, When));
    }

    [Fact]
    public void Pick_PrefersTheClosestInTime()
    {
        var candidates = new[] { C("earlier", 42.78, -71.23, -12), C("recent", 42.78, -71.23, -2), C("after", 42.78, -71.23, 5) };
        Assert.Equal("recent", IncidentGrouping.Pick(candidates, At4278, When));
    }

    private static GroupingCall Unlocated(string channel, string? service, string callType, string address, string? text = null) =>
        new("new", When.ToString("o"), channel, text, service, callType, address, null, null, null);

    private static IncidentCandidate Said(string channel, string service, string callType, string address, double minutes, string? text = null, double? lat = null) => new()
    {
        TransmissionId = "tx", IncidentId = "inc", AlphaTag = channel, Service = service, CallType = callType, Address = address,
        Transcription = text, Lat = lat, Lon = lat is null ? null : -71.23, Timestamp = When.AddMinutes(minutes).ToString("o"),
    };

    [Theory]
    // EMS and fire sent to one patient on their own channels; only one address was located.
    [InlineData("Lawrence EMS", "medical", "393 Chestnut Street", -2, true)]
    [InlineData("Lawrence EMS", "other", "393 Chestnut St, Lawrence", -14, true)]
    [InlineData("Lawrence EMS", "medical", "393 Chestnut Street", -16, false)] // too long ago for another channel
    [InlineData("Lawrence Fire", "medical", "393 Chestnut Street", -50, true)] // the same channel has an hour
    [InlineData("Lawrence EMS", "alarm", "393 Chestnut Street", -2, false)]
    [InlineData("Lawrence EMS", "medical", "391 Chestnut Street", -2, false)]
    public void Pick_MatchesAnUnlocatedAddressAcrossChannels(string channel, string callType, string address, double minutes, bool same) =>
        Assert.Equal(same ? "inc" : null, IncidentGrouping.Pick([Said(channel, "fire", callType, address, minutes, lat: 42.71)],
            Unlocated("Lawrence Fire", "fire", "medical", "393 Chestnut Street"), When));

    [Fact]
    public void Pick_LetsCoordinatesDecideBetweenTowns()
    {
        var call = Unlocated("Plaistow Fire", "fire", "medical", "70 Main Street") with { Lat = 42.83, Lon = -71.09 };
        Assert.Null(IncidentGrouping.Pick([Said("Salem Fire", "fire", "medical", "70 Main Street", -1, lat: 42.78)], call, When));
    }

    [Theory]
    [InlineData("19 Stickney Road", "19 Stickney Road for a male who fell", true)]
    [InlineData("19 Stickney Road", "Out with a plate at 19 Stickney Road", false)] // another event
    [InlineData("93 South", "93 South for a male who fell", false)]                  // a highway, not an address
    public void Pick_MatchesPoliceAndFireAtAnUnlocatedAddress(string address, string policeText, bool same) =>
        Assert.Equal(same ? "inc" : null, IncidentGrouping.Pick([Said("Plaistow Fire", "fire", "medical", address, -1, "Respond for a fall")],
            Unlocated("Plaistow PD", "police", "other", address, policeText), When));

    [Theory]
    [InlineData("Fire alarm to Henry Street Command. We're at the 20-minute mark.", "11 Henry Street", true)]
    [InlineData("Henry Street, Command, fire alarm.", "11 HENRY ST, SALEM, NH, 03079", true)]
    [InlineData("South Broadway Command", "53 South Broadway", true)]
    [InlineData("Henry Street Command", "Henry Street, Salem, NH", true)]
    [InlineData("Engine 1 is on Henry Street. Command, go ahead.", "11 Main Street", false)]
    [InlineData("Engine 1 is off at Henry Street", "11 Henry Street", false)]
    [InlineData("North Main Street Command", "40 Main Street", false)]
    [InlineData("Newington Command", "12 Newington Road", false)] // the town's
    [InlineData("93 Command", "93 South", false)]
    [InlineData("Henry Street Command", null, false)]
    public void NamesCommand_MatchesTheStreet(string text, string? address, bool names) =>
        Assert.Equal(names, IncidentGrouping.NamesCommand(text, address));

    [Theory]
    [InlineData("16 Shepherd Avenue, Salem, NH", "16 shepherd ave")]
    [InlineData("316 NORTH BROADWAY", "316 n broadway")]
    [InlineData("Main Street", null)]
    [InlineData("28", null)]
    [InlineData(null, null)]
    public void AddressKey_NormalizesSpelling(string? address, string? key) => Assert.Equal(key, IncidentGrouping.AddressKey(address));

    [Theory]
    // Both sent to the same thing.
    [InlineData("Respond with fire, female unconscious in the bathroom", "other", "Rescue 4 respond, unconscious", "medical", true)]
    [InlineData("Physical domestic, she has a head injury", "domestic_disturbance", "Rescue 2, stage for the police", "other", true)]
    [InlineData("Two-car accident, airbag deployment", "traffic_collision", "Engine 1, Rescue 1 for the MVA", "other", true)]
    [InlineData("Wires with an explosion, probably a transformer", "other", "Engine 2, burning in the wires", "fire", true)]
    // Only the address in common.
    [InlineData("Copy, stop. Mass plate 1 Alpha Bravo", "traffic_stop", "Alarm reset, nothing found", "alarm", false)]
    [InlineData("Report of a stolen bicycle", "theft", "84-year-old with chest pain", "medical", false)]
    public void PoliceAndFireMatch_NeedsTheSameEvent(string police, string policeType, string fire, string fireType, bool same) =>
        Assert.Equal(same, IncidentEvents.PoliceAndFireMatch(police, policeType, fire, fireType));
}
