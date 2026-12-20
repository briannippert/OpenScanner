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
