using Microsoft.AspNetCore.Mvc;
using Moq;
using OpenScanner.Server.Controllers;
using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Controllers;

public class SettingsControllerTests
{
    private readonly Mock<IDatabase> _dbMock;
    private readonly Mock<ITranscriptionService> _transcriptionMock;
    private readonly OpenScanner.Server.Audio.AudioMixer _mixer = new();
    private readonly SettingsController _controller;

    public SettingsControllerTests()
    {
        _dbMock = new Mock<IDatabase>();
        _transcriptionMock = new Mock<ITranscriptionService>();
        var ntfy = new NtfyNotificationService(Mock.Of<IRadioSource>(), _transcriptionMock.Object, _dbMock.Object,
            Mock.Of<IHttpClientFactory>(), TimeProvider.System, NullLogger<NtfyNotificationService>.Instance);
        _controller = new SettingsController(_dbMock.Object, _transcriptionMock.Object, ntfy, _mixer);
    }

    [Fact]
    public async Task StereoLayoutAppliesToCurrentPlan()
    {
        _mixer.SetLayout([1, 2, 3, 4]);
        Assert.IsType<OkResult>(await _controller.UpdateSetting("StereoLayout", "alternate"));
        _dbMock.Verify(db => db.SetSettingAsync("StereoLayout", "alternate"), Times.Once);
        Assert.Equal((0d, 1d), _mixer.PanFor(2));
        Assert.IsType<BadRequestObjectResult>(await _controller.UpdateSetting("StereoLayout", "invalid"));
        Assert.Equal((0d, 1d), _mixer.PanFor(2));
    }

    [Fact]
    public async Task GetSettings_ReturnsDictionary()
    {
        // Arrange
        var settings = new Dictionary<string, string> { { "Key", "Value" } };
        _dbMock.Setup(db => db.GetAllSettingsAsync()).ReturnsAsync(settings);

        // Act
        var result = await _controller.GetSettings();

        // Assert
        Assert.Equal("Value", result["Key"]);
    }

    [Fact]
    public async Task UpdateSetting_UpdatesKey()
    {
        // Act
        var result = await _controller.UpdateSetting("Theme", "Dark") as OkResult;

        // Assert
        Assert.NotNull(result);
        _dbMock.Verify(db => db.SetSettingAsync("Theme", "Dark"), Times.Once);
        _transcriptionMock.Verify(t => t.PrepareModel(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task UpdateSetting_TranscriptionModel_TriggersModelDownload()
    {
        // Act
        var result = await _controller.UpdateSetting("TranscriptionModel", "medium.en") as OkResult;

        // Assert
        Assert.NotNull(result);
        _dbMock.Verify(db => db.SetSettingAsync("TranscriptionModel", "medium.en"), Times.Once);
        _transcriptionMock.Verify(t => t.PrepareModel("medium.en"), Times.Once);
    }
}
