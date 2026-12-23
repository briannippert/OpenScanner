using Microsoft.AspNetCore.Mvc;
using Moq;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Controllers;

public class HistoryControllerTests
{
    private readonly Mock<IDatabase> _dbMock;
    private readonly HistoryController _controller;

    public HistoryControllerTests()
    {
        _dbMock = new Mock<IDatabase>();
        _controller = new HistoryController(_dbMock.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() },
        };
    }

    [Theory]
    [InlineData(28, 28)]
    [InlineData(7, 7)]
    // Out-of-range windows are clamped rather than rejected.
    [InlineData(0, 1)]
    [InlineData(5000, 90)]
    public async Task GetActivity_QueriesTheRequestedWindow(int requestedDays, int expectedDays)
    {
        DateTime? since = null;
        _dbMock.Setup(db => db.GetTransmissionHourlyCountsAsync(It.IsAny<DateTime>()))
            .Callback<DateTime>(d => since = d)
            .ReturnsAsync(new List<ActivityBucket> { new() { Hour = "2026-03-10T14:00:00Z", Count = 2 } });

        var result = await _controller.GetActivity(requestedDays);

        Assert.Single(result);
        Assert.NotNull(since);
        var windowDays = (DateTime.UtcNow - since!.Value).TotalDays;
        Assert.InRange(windowDays, expectedDays - 0.01, expectedDays + 0.01);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(200, 200)]
    [InlineData(0, 1)]
    [InlineData(5000, 500)]
    public async Task GetStats_ClampsTheTopLimit(int requestedTop, int expectedTop)
    {
        _dbMock.Setup(db => db.GetTransmissionStatsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), expectedTop, false))
            .ReturnsAsync(new TransmissionStats());

        await _controller.GetStats(1, requestedTop);

        _dbMock.Verify(db => db.GetTransmissionStatsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), expectedTop, false), Times.Once);
    }

    [Theory]
    [InlineData(7, 7)]
    [InlineData(-3, 1)]
    [InlineData(400, 90)]
    public async Task GetStats_ClampsTheWindowAndReportsIt(int requestedDays, int expectedDays)
    {
        DateTime? since = null, until = null;
        _dbMock.Setup(db => db.GetTransmissionStatsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), 10, false))
            .Callback<DateTime, DateTime, int, bool>((s, u, _, _) => { since = s; until = u; })
            .ReturnsAsync(new TransmissionStats { Summary = new StatsSummary { Transmissions = 5 } });

        var result = (await _controller.GetStats(requestedDays)).Value!;

        Assert.Equal(expectedDays, result.Days);
        Assert.Equal(5, result.Summary.Transmissions);
        Assert.InRange((DateTime.UtcNow - since!.Value).TotalDays, expectedDays - 0.01, expectedDays + 0.01);
        Assert.InRange((DateTime.UtcNow - until!.Value).TotalSeconds, 0, 5);
        Assert.Equal(since.Value.ToString("o"), result.From);
        Assert.Equal(until.Value.ToString("o"), result.To);
    }

    [Fact]
    public async Task GetStats_UsesACustomRangeAndPassesDetail()
    {
        DateTime? since = null, until = null;
        _dbMock.Setup(db => db.GetTransmissionStatsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), 10, true))
            .Callback<DateTime, DateTime, int, bool>((s, u, _, _) => { since = s; until = u; })
            .ReturnsAsync(new TransmissionStats());

        var result = (await _controller.GetStats(days: 7, from: "2026-03-01T05:00:00Z", to: "2026-03-03T17:00:00-05:00", detail: true)).Value!;

        Assert.Equal(new DateTime(2026, 3, 1, 5, 0, 0, DateTimeKind.Utc), since);
        Assert.Equal(new DateTime(2026, 3, 3, 22, 0, 0, DateTimeKind.Utc), until);
        Assert.Equal(3, result.Days);   // 2 days 17 hours, rounded up
        Assert.Equal("2026-03-01T05:00:00.0000000Z", result.From);
    }

    [Theory]
    [InlineData("2026-03-01", null)]
    [InlineData("nonsense", "2026-03-02")]
    [InlineData("2026-03-02", "2026-03-01")]
    [InlineData("2026-03-01", "2026-03-01")]
    [InlineData("2025-01-01", "2026-03-01")]
    public async Task GetStats_RejectsABadCustomRange(string? from, string? to)
    {
        var result = await _controller.GetStats(from: from, to: to);

        Assert.IsType<BadRequestObjectResult>(result.Result);
        _dbMock.Verify(db => db.GetTransmissionStatsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task GetHistory_ReturnsLogs()
    {
        // Arrange
        var logs = new List<CallLog> { new CallLog { Id = "1" } };
        _dbMock.Setup(db => db.GetHistoryAsync(100)).ReturnsAsync(logs);

        // Act
        var result = await _controller.GetHistory();

        // Assert
        Assert.Single(result);
    }

    [Fact]
    public async Task GetById_ReturnsLog_WhenFound()
    {
        // Arrange
        var log = new CallLog { Id = "log_123" };
        _dbMock.Setup(db => db.GetTransmissionByIdAsync("log_123")).ReturnsAsync(log);

        // Act
        var result = await _controller.GetById("log_123");

        // Assert
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(log, ok.Value);
    }

    [Fact]
    public async Task GetById_Returns404_WhenMissing()
    {
        // Arrange
        _dbMock.Setup(db => db.GetTransmissionByIdAsync("nope")).ReturnsAsync((CallLog?)null);

        // Act
        var result = await _controller.GetById("nope");

        // Assert
        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task GetYears_ReturnsYears()
    {
        // Arrange
        var years = new List<string> { "2023", "2024" };
        _dbMock.Setup(db => db.GetTransmissionYearsAsync()).ReturnsAsync(years);

        // Act
        var result = await _controller.GetYears();

        // Assert
        Assert.Equal(2, result.Count());
    }

    [Fact]
    public async Task GetMonths_ReturnsMonths()
    {
        // Arrange
        var months = new List<string> { "01", "02" };
        _dbMock.Setup(db => db.GetTransmissionMonthsAsync("2024")).ReturnsAsync(months);

        // Act
        var result = await _controller.GetMonths("2024");

        // Assert
        Assert.Equal(2, result.Count());
    }

    [Fact]
    public async Task GetDays_ReturnsDays()
    {
        // Arrange
        var days = new List<string> { "01", "15" };
        _dbMock.Setup(db => db.GetTransmissionDaysAsync("2024", "01")).ReturnsAsync(days);

        // Act
        var result = await _controller.GetDays("2024", "01");

        // Assert
        Assert.Equal(2, result.Count());
    }

    [Fact]
    public async Task GetChannelsForDay_ReturnsChannelData()
    {
        // Arrange
        var data = new List<dynamic> { new { Name = "Police", Count = 5 } };
        _dbMock.Setup(db => db.GetTransmissionChannelsAsync("2024", "01", "15")).ReturnsAsync(data);

        // Act
        var result = await _controller.GetChannelsForDay("2024", "01", "15");

        // Assert
        Assert.Single(result);
    }

    [Fact]
    public async Task GetFilteredTransmissions_ReturnsLogs()
    {
        // Arrange
        var logs = new List<CallLog> { new CallLog { Id = "1" } };
        _dbMock.Setup(db => db.GetTransmissionsAsync("2024", "01", "15", "Police", 155.0)).ReturnsAsync(logs);

        // Act
        var result = await _controller.GetFilteredTransmissions("2024", "01", "15", "Police", 155.0);

        // Assert
        Assert.Single(result);
    }

    [Fact]
    public async Task SearchTransmissions_ReturnsLogs()
    {
        // Arrange
        var logs = new List<CallLog> { new CallLog { Id = "1" } };
        _dbMock.Setup(db => db.SearchTransmissionsAsync("fire")).ReturnsAsync(logs);

        // Act
        var result = await _controller.SearchTransmissions("fire");

        // Assert
        Assert.Single(result);
    }

    [Fact]
    public async Task DeleteTransmission_DeletesLog()
    {
        // Act
        var result = await _controller.DeleteTransmission("log_123") as OkResult;

        // Assert
        Assert.NotNull(result);
        _dbMock.Verify(db => db.DeleteTransmissionAsync("log_123"), Times.Once);
    }

    [Fact]
    public async Task ClearHistory_ClearsAll()
    {
        // Act
        var result = await _controller.ClearHistory() as OkResult;

        // Assert
        Assert.NotNull(result);
        _dbMock.Verify(db => db.ClearHistoryAsync(), Times.Once);
    }

    [Theory]
    [InlineData(null, 100)]
    [InlineData("250", 250)]
    [InlineData("3", 25)]
    [InlineData("99999", 500)]
    [InlineData("lots", 100)]
    public async Task GetHistory_ReturnsTheConfiguredNumberOfCalls(string? setting, int expected)
    {
        _dbMock.Setup(db => db.GetSettingAsync(HistoryController.CallListSetting)).ReturnsAsync(setting);
        _dbMock.Setup(db => db.GetHistoryAsync(expected)).ReturnsAsync(new List<CallLog>());

        await _controller.GetHistory();

        _dbMock.Verify(db => db.GetHistoryAsync(expected), Times.Once);
        Assert.Equal(expected.ToString(), _controller.Response.Headers["X-Call-List-Length"].ToString());
    }
}
