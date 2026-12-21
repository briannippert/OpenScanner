using Microsoft.Extensions.Configuration;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

public class TranscriptionTimeoutTests
{
    [Theory]
    [InlineData(null, null, 600, 120)]
    [InlineData(null, "45", 45, 45)]
    [InlineData("900", "45", 900, 900)]     // the user's setting wins over the config file
    [InlineData("1", null, 30, 30)]
    [InlineData("99999", null, 3600, 3600)]
    [InlineData("abc", null, 600, 120)]
    public async Task UsesTheSettingThenTheConfigThenTheDefault(string? setting, string? config, int local, int remote)
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.GetSettingAsync(It.IsAny<string>())).ReturnsAsync(setting!);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Transcription:TimeoutSeconds"] = config,
            ["Transcription:RemoteTimeoutSeconds"] = config,
        }).Build();

        Assert.Equal(TimeSpan.FromSeconds(local), await TranscriptionTimeout.LocalAsync(db.Object, configuration));
        Assert.Equal(TimeSpan.FromSeconds(remote), await TranscriptionTimeout.RemoteAsync(db.Object, configuration));
    }
}
