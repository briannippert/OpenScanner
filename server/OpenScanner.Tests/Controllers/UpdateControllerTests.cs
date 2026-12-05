using Microsoft.AspNetCore.Mvc;
using Moq;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Controllers;

public class UpdateControllerTests
{
    private readonly Mock<IUpdateService> _update = new();
    private readonly UpdateController _controller;
    private readonly UpdateStatus _status = new() { State = "available" };

    public UpdateControllerTests()
    {
        _update.Setup(u => u.GetStatus()).Returns(_status);
        _update.Setup(u => u.CheckAsync(It.IsAny<bool>())).ReturnsAsync(_status);
        _update.Setup(u => u.SetChannelAsync(It.IsAny<string>())).ReturnsAsync(_status);
        _controller = new UpdateController(_update.Object);
    }

    [Fact]
    public void Status_ReturnsTheSnapshot()
    {
        Assert.Same(_status, Assert.IsType<OkObjectResult>(_controller.GetStatus()).Value);
    }

    [Fact]
    public async Task Check_ForcesACheck()
    {
        Assert.Same(_status, Assert.IsType<OkObjectResult>(await _controller.Check()).Value);
        _update.Verify(u => u.CheckAsync(true));
    }

    [Theory]
    [InlineData("stable", "stable")]
    [InlineData(" BETA ", "beta")]
    public async Task SetChannel_NormalizesKnownChannels(string requested, string expected)
    {
        Assert.IsType<OkObjectResult>(await _controller.SetChannel(new UpdateController.ChannelRequest(requested)));
        _update.Verify(u => u.SetChannelAsync(expected));
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("")]
    [InlineData(null)]
    public async Task SetChannel_RejectsAnythingElse(string? requested)
    {
        Assert.IsType<BadRequestObjectResult>(await _controller.SetChannel(new UpdateController.ChannelRequest(requested!)));
        Assert.IsType<BadRequestObjectResult>(await _controller.SetChannel(null!));
        _update.Verify(u => u.SetChannelAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void Start_Returns202_ThenConflictWhileRunning()
    {
        _update.SetupSequence(u => u.TryStartUpdate()).Returns(true).Returns(false);

        Assert.Same(_status, Assert.IsType<AcceptedResult>(_controller.Start()).Value);
        Assert.IsType<ConflictObjectResult>(_controller.Start());
    }
}
