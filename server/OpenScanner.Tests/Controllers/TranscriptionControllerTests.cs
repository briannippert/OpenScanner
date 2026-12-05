using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Controllers;

public class TranscriptionControllerTests
{
    private readonly Mock<IBackfillService> _backfill = new();
    private readonly BackfillStatus _status = new(true, 3, 1, 1, 0, "a.wav", null, null, "Re-transcribing…");
    private Func<HttpRequestMessage, HttpResponseMessage> _respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

    public TranscriptionControllerTests()
    {
        _backfill.Setup(b => b.GetStatus()).Returns(_status);
    }

    private TranscriptionController Create()
    {
        var http = new StubHttpHandler(req => _respond(req));
        var remote = new RemoteTranscriptionClient(
            http.Factory(), Mock.Of<IDatabase>(), new ConfigurationBuilder().Build(),
            NullLogger<RemoteTranscriptionClient>.Instance);
        return new TranscriptionController(_backfill.Object, remote, Mock.Of<IDatabase>(), NullLogger<TranscriptionController>.Instance);
    }

    [Fact]
    public void Backfill_StatusStartAndStop_ReturnTheStatus()
    {
        var controller = Create();

        Assert.Same(_status, Assert.IsType<OkObjectResult>(controller.GetBackfillStatus()).Value);
        Assert.Same(_status, Assert.IsType<OkObjectResult>(controller.StartBackfill()).Value);
        Assert.Same(_status, Assert.IsType<OkObjectResult>(controller.StopBackfill()).Value);

        _backfill.Verify(b => b.Start(), Times.Once);
        _backfill.Verify(b => b.Stop(), Times.Once);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("/relative/path")] // parses as file:// on Linux
    [InlineData("file:///etc/passwd")]
    [InlineData("gpu-box:9000")]
    public async Task RemoteEndpoints_RejectBadUrls(string url)
    {
        var controller = Create();
        Assert.IsType<BadRequestObjectResult>(await controller.GetRemoteModels(url, default));
        Assert.IsType<BadRequestObjectResult>(await controller.GetRemoteHealth(url, default));
    }

    [Fact]
    public async Task RemoteModels_ListsModels_FallingBackToTheIdForALabel()
    {
        _respond = req => req.RequestUri!.AbsolutePath == "/models"
            ? StubHttpHandler.Json("""{ "models": [ { "id": "small", "label": "Small" }, { "id": "tiny" }, { "label": "no id" } ] }""")
            : new HttpResponseMessage(HttpStatusCode.NotFound);

        var ok = Assert.IsType<OkObjectResult>(await Create().GetRemoteModels("http://gpu-box:9000", default));
        var models = Assert.IsAssignableFrom<IReadOnlyList<RemoteModel>>(ok.Value);

        Assert.Equal([new RemoteModel("small", "Small"), new RemoteModel("tiny", "tiny")], models);
    }

    [Fact]
    public async Task RemoteModels_Returns502_WhenTheServerFails()
    {
        _respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        var result = Assert.IsType<ObjectResult>(await Create().GetRemoteModels("http://gpu-box:9000", default));
        Assert.Equal(502, result.StatusCode);
    }

    [Fact]
    public async Task RemoteHealth_PassesTheServersAnswerThrough()
    {
        _respond = _ => StubHttpHandler.Json("""{ "status": "ok", "gpu": true }""");

        var ok = Assert.IsType<OkObjectResult>(await Create().GetRemoteHealth("http://gpu-box:9000", default));
        var json = JsonSerializer.SerializeToElement(ok.Value);

        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.Equal("ok", json.GetProperty("health").GetProperty("status").GetString());
    }

    [Fact]
    public async Task RemoteHealth_Returns502_WhenUnreachable()
    {
        _respond = _ => throw new HttpRequestException("connection refused");
        var result = Assert.IsType<ObjectResult>(await Create().GetRemoteHealth("http://gpu-box:9000", default));
        Assert.Equal(502, result.StatusCode);
    }
}
