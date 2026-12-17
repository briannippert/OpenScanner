using Microsoft.AspNetCore.Mvc;
using Moq;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Controllers;

public class TenCodesControllerTests
{
    private readonly Mock<IDatabase> _dbMock = new();
    private readonly TenCodesController _controller;

    public TenCodesControllerTests()
    {
        _controller = new TenCodesController(_dbMock.Object);
    }

    [Theory]
    [InlineData("nh", "04", "NH", "4")]
    [InlineData("NH", "70l", "NH", "70L")]
    [InlineData("all", "0", "ALL", "0")]
    public async Task Save_NormalizesStateAndCode(string state, string code, string savedState, string savedCode)
    {
        Assert.IsType<OkObjectResult>(await _controller.Save(state, code, new(" Received ")));

        _dbMock.Verify(db => db.SaveTenCodeOverrideAsync(It.Is<TenCodeOverride>(o =>
            o.State == savedState && o.Code == savedCode && o.Meaning == "Received" && !o.Hidden)), Times.Once);
    }

    [Theory]
    [InlineData("New Hampshire", "4", "Received")]
    [InlineData("N1", "4", "Received")]
    [InlineData("NH", "four", "Received")]
    [InlineData("NH", "1234", "Received")]
    [InlineData("NH", "4\n", "")]
    [InlineData("NH", "4", "  ")]
    [InlineData("NH", "4", null)]
    public async Task Save_RejectsInvalidInput(string state, string code, string? meaning)
    {
        Assert.IsType<BadRequestObjectResult>(await _controller.Save(state, code, new(meaning)));
        _dbMock.Verify(db => db.SaveTenCodeOverrideAsync(It.IsAny<TenCodeOverride>()), Times.Never);
    }

    [Fact]
    public async Task Save_RejectsALongMeaning() =>
        Assert.IsType<BadRequestObjectResult>(await _controller.Save("NH", "4", new(new string('x', 201))));

    [Fact]
    public async Task Save_HidingNeedsNoMeaning()
    {
        Assert.IsType<OkObjectResult>(await _controller.Save("NH", "4", new(null, true)));
        _dbMock.Verify(db => db.SaveTenCodeOverrideAsync(It.Is<TenCodeOverride>(o => o.Hidden && o.Meaning == "")), Times.Once);
    }

    [Fact]
    public async Task Reset_DeletesTheNormalizedCode()
    {
        Assert.IsType<OkResult>(await _controller.Reset("nh", "04"));
        _dbMock.Verify(db => db.DeleteTenCodeOverrideAsync("NH", "4"), Times.Once);
    }
}
