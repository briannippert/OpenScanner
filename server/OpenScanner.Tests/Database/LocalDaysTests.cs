using OpenScanner.Server;
using Xunit;

namespace OpenScanner.Tests;

public class LocalDaysTests
{
    [Theory]
    [InlineData("America/New_York", "2026-03-08", "2026-03-08T05:00:00.0000000Z", 23)] // clocks go forward at 2:00
    [InlineData("America/New_York", "2026-11-01", "2026-11-01T04:00:00.0000000Z", 25)]
    [InlineData("America/Havana", "2026-03-08", "2026-03-08T05:00:00.0000000Z", 23)] // no midnight: 0:00 becomes 1:00
    [InlineData("America/Havana", "2024-11-03", "2024-11-03T04:00:00.0000000Z", 25)] // two midnights
    [InlineData("UTC", "2026-12-21", "2026-12-21T00:00:00.0000000Z", 24)]
    public void DaysStartWhereTheLocalDateChanges(string zoneId, string date, string start, int hours)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var day = DateOnly.Parse(date);
        Assert.Equal(start, LocalDays.StartUtc(day, zone));
        var utc = DateTime.Parse(start).ToUniversalTime();
        Assert.Equal(utc.AddHours(hours).ToString("o"), LocalDays.StartUtc(day.AddDays(1), zone));
        Assert.Equal(day, LocalDays.Of(start, zone));
        Assert.Equal(day.AddDays(-1), LocalDays.Of(utc.AddTicks(-1).ToString("o"), zone));
    }

    [Fact]
    public void SomethingElseHasNoDay() => Assert.Null(LocalDays.Of("not a time"));
}
