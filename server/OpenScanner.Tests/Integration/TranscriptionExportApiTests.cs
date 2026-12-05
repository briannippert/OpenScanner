using Microsoft.Extensions.DependencyInjection;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests;

public class TranscriptionExportApiTests : IClassFixture<TempDbWebAppFactory>
{
    private readonly TempDbWebAppFactory _factory;

    public TranscriptionExportApiTests(TempDbWebAppFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Export_ReturnsOnlyTranscribedRows_AsCsvAttachment()
    {
        var db = _factory.Services.GetRequiredService<IDatabase>();
        var t0 = DateTime.UtcNow.AddDays(-1);
        await db.SaveTransmissionAsync(new CallLog("ItExport_a", t0.ToString("o"), 154.43, "ItExportFire", "Dispatch", null, null, null, 3.2, "Engine 5, respond to \"Main St\"", 1234, 5));
        await db.SaveTransmissionAsync(new CallLog("ItExport_b", t0.AddSeconds(1).ToString("o"), 154.43, "ItExportFire", "", null, null, null, 1.0));

        var response = await _factory.CreateClient().GetAsync("/api/transcription/export");
        response.EnsureSuccessStatusCode();

        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        var lines = (await response.Content.ReadAsStringAsync()).TrimStart('﻿').Split("\r\n".ToCharArray(), StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("timestamp_utc,", lines[0]);
        var mine = lines.Where(l => l.Contains("ItExportFire")).ToList();
        Assert.Single(mine);
        Assert.Contains("\"Engine 5, respond to \"\"Main St\"\"\"", mine[0]);
        Assert.Contains(",154.4300,", mine[0]);
        Assert.Contains(",3.2,1234,5,", mine[0]);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("plain", "\"plain\"")]
    [InlineData("line1\nline2", "\"line1 line2\"")]
    [InlineData("=HYPERLINK(1)", "\"'=HYPERLINK(1)\"")]
    public void Csv_QuotesAndNeutralizesFormulas(string? input, string expected)
    {
        Assert.Equal(expected, TranscriptionController.Csv(input));
    }
}
