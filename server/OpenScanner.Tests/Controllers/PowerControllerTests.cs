using Microsoft.AspNetCore.Mvc;
using Moq;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Controllers;

public class PowerControllerTests
{
    private readonly Mock<IHostPowerService> _power = new();
    private readonly PowerController _controller;

    public PowerControllerTests()
    {
        _controller = new PowerController(_power.Object);
    }

    [Fact]
    public void GetStatus_ReturnsTheServiceStatus()
    {
        var status = new HostPowerStatus { CanReboot = true };
        _power.Setup(p => p.GetStatus()).Returns(status);

        var result = Assert.IsType<OkObjectResult>(_controller.GetStatus());
        Assert.Equal(status, result.Value);
    }

    [Fact]
    public void Reboot_Returns202_WhenScheduled()
    {
        _power.Setup(p => p.TryScheduleReboot()).Returns(true);
        _power.Setup(p => p.GetStatus()).Returns(new HostPowerStatus { CanReboot = true, RebootPending = true });

        var result = Assert.IsType<AcceptedResult>(_controller.Reboot());
        Assert.True(Assert.IsType<HostPowerStatus>(result.Value).RebootPending);
    }

    [Fact]
    public void Reboot_Returns409_WhenUnsupported()
    {
        _power.Setup(p => p.TryScheduleReboot()).Returns(false);
        _power.Setup(p => p.GetStatus()).Returns(new HostPowerStatus { CanReboot = false, Reason = "nope" });

        Assert.IsType<ConflictObjectResult>(_controller.Reboot());
    }
}
