using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

public class DispatchTextTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("... ... ... ...")]
    [InlineData("Beep.")]
    [InlineData("Fire radio.")]
    [InlineData("Fire radio.\n Thank you.")]
    [InlineData("Fire radio. Copy, received, 10-4.")]
    [InlineData("*music*")]
    [InlineData("[BLANK_AUDIO] (phone ringing in the background)")]
    [InlineData("Fire. Fire. Fire. Fire. Fire.")]
    [InlineData("Phone ringing. Phone ringing. Phone ringing.")]
    [InlineData("Phone ringing. Phone ringing. Phone")]
    public void TonesOnlyTranscripts_AreNotDispatches(string? text) => Assert.False(DispatchText.IsDispatch(text));

    [Theory]
    [InlineData("Fire radio. Engine 2 respond to 7 Example Road")]
    [InlineData("Medical pending, 7 Example Road.")]
    [InlineData("Fire.\n9 Example Road, low heart rate")]
    [InlineData("Ambulance 4, 3 Example Lane. Ambulance 4, 3 Example Lane.")]
    public void SpokenDispatches_AreKept(string text) => Assert.True(DispatchText.IsDispatch(text));
}
