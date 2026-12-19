using OpenScanner.Server.Trunking;
using Xunit;

namespace OpenScanner.Tests.Trunking;

public class TrunkWindowTests
{
    [Fact]
    public void MovesToTheBusiestPartThatStillHasEveryChannel()
    {
        var calls = new Dictionary<double, int> { [853.0] = 5, [853.4] = 5, [850.0] = 1, [860.0] = 50 };
        double centre = TrunkWindow.Centre(851.75, [851.5], calls);
        Assert.All(new[] { 851.5, 853.0, 853.4 }, f => Assert.True(TrunkWindow.Contains(centre, f)));
        Assert.Equal(10, TrunkWindow.Score(centre, calls));
        Assert.True(TrunkWindow.IsWorthMoving(851.75, centre, calls));
    }

    [Fact]
    public void StaysPutWithoutAReason()
    {
        Assert.Equal(851.75, TrunkWindow.Centre(851.75, [851.5], new Dictionary<double, int>()));
        Assert.Equal(851.75, TrunkWindow.Centre(851.75, [851.5], new Dictionary<double, int> { [852.0] = 5 }));
        // The configured channels already fill the window.
        Assert.Equal(852.7, TrunkWindow.Centre(852.7, [851.5, 853.9], new Dictionary<double, int> { [854.2] = 5 }));
        var few = new Dictionary<double, int> { [852.0] = 40, [853.4] = 5 };
        Assert.False(TrunkWindow.IsWorthMoving(851.75, 852.4, few));
    }

    [Fact]
    public void KeepsCallsOffTheCentre()
    {
        var calls = new Dictionary<double, int> { [852.4] = 1, [853.3] = 9 };
        double centre = TrunkWindow.Centre(851.75, [851.5], calls);
        Assert.Equal(10, TrunkWindow.Score(centre, calls));
        Assert.All(calls.Keys, f => Assert.True(Math.Abs(f - centre) > 0.01));
    }

    [Fact]
    public void HistoryKeepsTheLatestSamplesInOrder()
    {
        var history = new IqHistory(50); // 40 bytes
        Assert.Empty(history.ToArray());
        history.Append(Enumerable.Range(0, 30).Select(i => (byte)i).ToArray());
        Assert.Equal(30, history.ToArray().Length);
        history.Append(Enumerable.Range(30, 30).Select(i => (byte)i).ToArray());
        Assert.Equal(Enumerable.Range(20, 40).Select(i => (byte)i), history.ToArray());
        history.Append(Enumerable.Range(0, 100).Select(i => (byte)i).ToArray());
        Assert.Equal(Enumerable.Range(60, 40).Select(i => (byte)i), history.ToArray());
    }
}
