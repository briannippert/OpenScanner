using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Controllers;

public class PowerDmsControllerTests
{
    private const string DocList = """
        { "data": [
            { "id": "100", "name": "March 4, 2026 Daily Log", "publicUrl": "" },
            { "id": "105", "name": "March 4, 2026 Daily Log (revised)", "publicUrl": "" },
            { "id": "200", "name": "March 5, 2026 Daily Log", "publicUrl": "" },
            { "id": "300", "name": "March 6, 2026 Staffing Memo", "publicUrl": "" },
            { "id": "999", "name": "March 8, 2026 Daily Log", "publicUrl": "" },
            { "id": "1000", "name": "March 8, 2026 Daily Log (revised)", "publicUrl": "" }
        ] }
        """;

    private readonly Mock<IDatabase> _db = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-03-06T12:00:00Z"));
    private readonly Dictionary<string, string?> _config = new();
    private HttpStatusCode _pdfStatus = HttpStatusCode.OK;
    private bool _listFails;
    private bool _timesOut;
    private readonly StubHttpHandler _http;

    public PowerDmsControllerTests()
    {
        _http = new StubHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (_timesOut)
                throw new TaskCanceledException("HttpClient.Timeout elapsed");
            if (path.EndsWith("/download"))
                return new HttpResponseMessage(_pdfStatus) { Content = new ByteArrayContent("%PDF"u8.ToArray()) };
            if (_listFails)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            return StubHttpHandler.Json(DocList);
        });
    }

    private PowerDmsController Create(PowerDmsClient? client = null) => new(
        new ConfigurationBuilder().AddInMemoryCollection(_config).Build(),
        _db.Object,
        client ?? new PowerDmsClient(_http.Factory(), _time),
        NullLogger<PowerDmsController>.Instance);

    private void Department(string? dept) =>
        _db.Setup(d => d.GetSettingAsync("PowerDmsDepartment")).ReturnsAsync(dept);

    private int ListRequests => _http.Requests.Count(u => u.AbsolutePath.EndsWith("/documents"));

    [Fact]
    public async Task Config_PrefersTheDatabaseSetting_OverAppSettings()
    {
        Department("  springfield-pd ");
        _config["PowerDMS:Department"] = "fallback";

        var ok = Assert.IsType<OkObjectResult>(await Create().GetConfig());
        Assert.Equal("springfield-pd", Assert.IsType<PowerDmsConfigResponse>(ok.Value).Department);
    }

    [Fact]
    public async Task Config_FallsBackToAppSettings_ThenNull()
    {
        Department(null);
        _config["PowerDMS:Department"] = "fallback";
        var ok = Assert.IsType<OkObjectResult>(await Create().GetConfig());
        Assert.Equal("fallback", Assert.IsType<PowerDmsConfigResponse>(ok.Value).Department);

        _config.Clear();
        ok = Assert.IsType<OkObjectResult>(await Create().GetConfig());
        Assert.Null(Assert.IsType<PowerDmsConfigResponse>(ok.Value).Department);
    }

    [Theory]
    [InlineData(2026, 3, 5, true)]
    [InlineData(2026, 3, 6, false)] // only a memo that day
    [InlineData(2026, 3, 7, false)]
    [InlineData(2026, 2, 30, false)] // not a date
    public async Task Check_ReportsWhetherADailyLogExists(int y, int m, int d, bool expected)
    {
        Department("pd");
        var ok = Assert.IsType<OkObjectResult>(await Create().CheckDailyLog(y, m, d, default));
        Assert.Equal(expected, Assert.IsType<PowerDmsCheckResponse>(ok.Value).Exists);
    }

    [Fact]
    public async Task Check_IsFalseWithoutADepartment_AndDoesNotCallOut()
    {
        Department(null);
        var ok = Assert.IsType<OkObjectResult>(await Create().CheckDailyLog(2026, 3, 5, default));
        Assert.False(Assert.IsType<PowerDmsCheckResponse>(ok.Value).Exists);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Check_Returns503_WhenTheListCannotBeFetched()
    {
        Department("pd");
        _listFails = true;
        var result = Assert.IsType<ObjectResult>(await Create().CheckDailyLog(2026, 3, 5, default));
        Assert.Equal(503, result.StatusCode);
    }

    [Fact]
    public async Task DailyLog_ProxiesTheNewestMatchingPdf()
    {
        Department("pd");
        var file = Assert.IsType<FileStreamResult>(await Create().GetDailyLog(2026, 3, 4, default));

        Assert.Equal("application/pdf", file.ContentType);
        Assert.Equal("DailyLog-2026-03-04.pdf", file.FileDownloadName);
        Assert.Contains(_http.Requests, u => u.AbsolutePath == "/pd/documents/105/download");
    }

    [Fact]
    public async Task DailyLog_StatusCodes()
    {
        Department(null);
        Assert.Equal(503, Assert.IsType<ObjectResult>(await Create().GetDailyLog(2026, 3, 4, default)).StatusCode);

        Department("pd");
        Assert.IsType<BadRequestObjectResult>(await Create().GetDailyLog(2026, 13, 1, default));
        Assert.IsType<NotFoundObjectResult>(await Create().GetDailyLog(2026, 3, 7, default));

        _pdfStatus = HttpStatusCode.Forbidden;
        Assert.Equal(503, Assert.IsType<ObjectResult>(await Create().GetDailyLog(2026, 3, 4, default)).StatusCode);
    }

    [Fact]
    public async Task DocumentList_IsCachedForAnHour()
    {
        Department("pd");
        var client = new PowerDmsClient(_http.Factory(), _time);

        await Create(client).CheckDailyLog(2026, 3, 4, default);
        await Create(client).CheckDailyLog(2026, 3, 5, default);
        Assert.Equal(1, ListRequests);

        _time.Advance(TimeSpan.FromMinutes(61));
        await Create(client).CheckDailyLog(2026, 3, 5, default);
        Assert.Equal(2, ListRequests);
    }

    [Fact]
    public async Task DocumentList_IsCachedPerDepartment()
    {
        // Changing the department in settings must not keep serving the old one's logs.
        var client = new PowerDmsClient(_http.Factory(), _time);

        Department("north");
        await Create(client).CheckDailyLog(2026, 3, 4, default);
        Department("south");
        await Create(client).CheckDailyLog(2026, 3, 4, default);

        Assert.Contains(_http.Requests, u => u.AbsolutePath == "/north/documents");
        Assert.Contains(_http.Requests, u => u.AbsolutePath == "/south/documents");
    }

    [Fact]
    public async Task DepartmentIsEscapedInTheUrl()
    {
        Department("../admin");
        await Create().CheckDailyLog(2026, 3, 4, default);

        var uri = Assert.Single(_http.Requests);
        Assert.Equal("public.powerdms.com", uri.Host);
        Assert.StartsWith("/..%2Fadmin/", uri.AbsolutePath);
    }

    [Fact]
    public async Task DailyLog_NewestIsChosenNumerically()
    {
        Department("pd");
        await Create().GetDailyLog(2026, 3, 8, default);
        Assert.Contains(_http.Requests, u => u.AbsolutePath == "/pd/documents/1000/download");
    }

    [Fact]
    public async Task UpstreamTimeout_IsA503_NotAnUnhandledCancellation()
    {
        // HttpClient reports its own timeout as a TaskCanceledException.
        Department("pd");
        _timesOut = true;

        Assert.Equal(503, Assert.IsType<ObjectResult>(await Create().CheckDailyLog(2026, 3, 5, default)).StatusCode);
        Assert.Equal(503, Assert.IsType<ObjectResult>(await Create().GetDailyLog(2026, 3, 5, default)).StatusCode);
    }

    [Fact]
    public async Task ACallerLeavingMidFetch_DoesNotThrowTheSharedListAway()
    {
        Department("pd");
        using var leaving = new CancellationTokenSource();
        var http = new StubHttpHandler(_ =>
        {
            leaving.Cancel(); // the visitor closes the page while PowerDMS is answering
            return StubHttpHandler.Json(DocList);
        });
        var client = new PowerDmsClient(http.Factory(), _time);

        await client.FindDailyLogAsync("pd", new DateOnly(2026, 3, 5), leaving.Token);
        await client.FindDailyLogAsync("pd", new DateOnly(2026, 3, 5));

        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task ACancelledRequest_IsRethrown_NotReportedAsA503()
    {
        Department("pd");
        using var gone = new CancellationTokenSource();
        gone.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create().CheckDailyLog(2026, 3, 5, gone.Token));
    }
}
