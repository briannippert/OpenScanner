using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Audio;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using OpenScanner.Server.Trunking;
using OpenScanner.Tests.Devices;
using Xunit;

namespace OpenScanner.Tests.Trunking;

/// <summary>
/// Runs the tests on their own. They decode several channels at once in real time, and lose calls when
/// other tests keep the processor busy.
/// </summary>
[CollectionDefinition(nameof(TrunkedSystemCollection), DisableParallelization = true)]
public class TrunkedSystemCollection;

/// <summary>
/// A whole trunked system through the production code: only the dongle is replaced, by a program that
/// plays <see cref="TrunkingFixture"/> in real time.
/// </summary>
[Collection(nameof(TrunkedSystemCollection))]
public class TrunkedSystemTests
{
    private static readonly Channel System = new()
    {
        Id = 1, Frequency = TrunkingFixture.ControlMhz, Mode = "P25", AlphaTag = "County", P25Trunking = true, P25Demodulation = "auto",
    };

    [Fact]
    public async Task FollowsCallsInBothPhasesAtOnce()
    {
        if (OperatingSystem.IsWindows() || !OffAirFixtures.DecoderToolsAvailable()) return;
        var (recordings, states) = await Play(null);

        var calls = recordings.Started.ToDictionary(s => recordings.IdsFor(s).Tgt!.Value);
        Assert.Equal([TrunkingFixture.Phase1Talkgroup, TrunkingFixture.Slot1Talkgroup, TrunkingFixture.Slot2Talkgroup], calls.Keys.Order());
        Check(TrunkingFixture.Phase1Talkgroup, OffAirFixtures.SourceId, TrunkingFixture.Phase1Mhz);
        Check(TrunkingFixture.Slot1Talkgroup, TrunkingFixture.Slot1Source, TrunkingFixture.Phase2Mhz);
        Check(TrunkingFixture.Slot2Talkgroup, TrunkingFixture.Slot2Source, TrunkingFixture.Phase2Mhz);
        Assert.Equal(3, recordings.Stopped.Count);

        // All at the same time, and shown as one channel.
        var busiest = states.Select(s => s.ParallelChannels!.Single()).MaxBy(p => p.Trunk!.Calls.Count(c => c.IsActive))!;
        Assert.Equal(3, busiest.Trunk!.Calls.Count(c => c.IsActive));
        Assert.True(busiest is { IsActive: true, IsRecording: true });
        Assert.Equal(("BEE00", "2D1", "2D4"), (busiest.Trunk.Wacn, busiest.Trunk.SystemId, busiest.Trunk.Nac));

        var last = states[^1].ParallelChannels!.Single();
        Assert.Equal((3, 1), (last.Trunk!.Followed, last.Trunk.Missed));
        Assert.Equal([TrunkingFixture.OutsideMhz], last.Trunk.OutsideFrequencies);
        Assert.True(last.Quality!.Checks > 50);
        Assert.True(last.Quality.Errors <= 1, $"{last.Quality.Errors} control messages failed");

        void Check(int talkgroup, int source, double frequency)
        {
            var call = calls[talkgroup];
            Assert.Equal(source, recordings.IdsFor(call).Src);
            Assert.Equal(frequency, call.Channel.Frequency, 5);
            Assert.Same(System, call.Channel.Configured);
            Assert.True(recordings.LoudSecondsOn(call.Channel.Frequency) > 1, $"talkgroup {talkgroup} is near-silent");
        }
    }

    [Fact]
    public async Task FollowsOnlyTheChosenTalkgroups()
    {
        if (OperatingSystem.IsWindows() || !OffAirFixtures.DecoderToolsAvailable()) return;
        var (recordings, states) = await Play($"{TrunkingFixture.Slot2Talkgroup}");

        var call = Assert.Single(recordings.Started);
        Assert.Equal((TrunkingFixture.Slot2Source, TrunkingFixture.Slot2Talkgroup), recordings.IdsFor(call));
        Assert.Equal(0, states[^1].ParallelChannels!.Single().Trunk!.Missed);
    }

    private static async Task<(FakeRecordingService, List<ScannerState>)> Play(string? talkgroups)
    {
        System.P25Talkgroups = talkgroups;
        var folder = Directory.CreateTempSubdirectory("openscanner-trunk-").FullName;
        try
        {
            string pipe = Path.Combine(folder, "iq"), program = Path.Combine(folder, "rtl_sdr");
            Process.Start("mkfifo", pipe)!.WaitForExit();
            File.WriteAllText(program, $"#!/bin/sh\nexec cat '{pipe}'\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            var db = new Mock<IDatabase>();
            db.Setup(d => d.GetAllFireTonesAsync()).ReturnsAsync([]);
            var channels = new Mock<IChannelService>();
            channels.Setup(c => c.Channels).Returns([System]);
            var decoders = new Mock<IDecoderFactory>();
            decoders.Setup(d => d.GetDecoder("P25")).Returns(() => new P25(NullLogger<P25>.Instance));
            var recordings = new FakeRecordingService();
            using var device = new RtlDevice(
                db.Object, NullLogger<RtlDevice>.Instance, NullLoggerFactory.Instance,
                new ToneDetector(db.Object, NullLogger<ToneDetector>.Instance),
                new Mdc1200Decoder(NullLogger<Mdc1200Decoder>.Instance),
                decoders.Object, recordings, channels.Object, new AudioMixer()) { CaptureProgram = program };
            var states = new List<ScannerState>();
            device.OnStateChanged += s => { lock (states) if (s.ParallelChannels != null) states.Add(s); };

            var iq = TrunkingFixture.Generate(System.Frequency + ScanBanks.SingleChannelOffsetMHz);
            device.Start();
            await using (var capture = new FileStream(pipe, FileMode.Open, FileAccess.Write))
            {
                var clock = Stopwatch.StartNew();
                const int chunk = TrunkingFixture.SampleRate / 50 * 2;
                for (int at = 0; at < iq.Length; at += chunk)
                {
                    await capture.WriteAsync(iq.AsMemory(at, Math.Min(chunk, iq.Length - at)));
                    var ahead = TimeSpan.FromSeconds((double)at / 2 / TrunkingFixture.SampleRate) - clock.Elapsed;
                    if (ahead > TimeSpan.Zero) await Task.Delay(ahead);
                }
                // Silence, for the calls to end in.
                var silence = new byte[chunk];
                Array.Fill(silence, (byte)127);
                for (int i = 0; i < 200; i++)
                {
                    await capture.WriteAsync(silence);
                    await Task.Delay(20);
                }
            }
            device.Stop();
            lock (states) return (recordings, [.. states]);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>Only the capture's command line and the decoder's output matter here, so nothing is decoded.</summary>
    [Fact]
    public async Task MovesTheCaptureToWhereTheCallsAre_AndHoldsTheWholeSystem()
    {
        if (OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("openscanner-trunk-").FullName;
        try
        {
            string log = Path.Combine(folder, "args"), program = Path.Combine(folder, "rtl_sdr");
            File.WriteAllText(program, $"#!/bin/sh\necho \"$@\" >> '{log}'\nwhile :; do head -c 96000 /dev/urandom; sleep 0.02; done\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            var system = new Channel { Frequency = 851.5, Mode = "P25", AlphaTag = "County", P25Trunking = true };
            var analog = new Channel { Frequency = 851.6, Mode = "NFM", AlphaTag = "Other" };
            var db = new Mock<IDatabase>();
            db.Setup(d => d.GetAllFireTonesAsync()).ReturnsAsync([]);
            var channels = new Mock<IChannelService>();
            channels.Setup(c => c.Channels).Returns([system, analog]);
            var decoder = new Mock<IDecoder>();
            decoder.Setup(d => d.StartAsync(It.IsAny<Channel>(), It.IsAny<CancellationToken>()))
                .Returns((Channel _, CancellationToken t) => Task.Delay(Timeout.Infinite, t).ContinueWith(_ => { }));
            var decoders = new Mock<IDecoderFactory>();
            decoders.Setup(d => d.GetDecoder("P25")).Returns(decoder.Object);
            using var device = new RtlDevice(
                db.Object, NullLogger<RtlDevice>.Instance, NullLoggerFactory.Instance,
                new ToneDetector(db.Object, NullLogger<ToneDetector>.Instance),
                new Mdc1200Decoder(NullLogger<Mdc1200Decoder>.Instance),
                decoders.Object, new FakeRecordingService(), channels.Object, new AudioMixer()) { CaptureProgram = program };

            device.Start();
            await Until(() => Centres().Length == 1 && device.GetState().ParallelChannels?.Length == 2);
            foreach (var line in new[]
            {
                "  Channel Identifier [1] BW [68] Transmit Offset [0978]", "  Channel Spacing [064] Base Frequency [0A250BC0] [851000000]",
                "  Channel 1 [10A0] Group 1 [5][0005]", "  Channel 1 [10A8] Group 1 [6][0006]", "  Channel 1 [10B0] Group 1 [7][0007]", // 853.0, 853.1, 853.2
            }) decoder.Raise(d => d.OnMetadata += null, line);
            await Until(() => Centres().Length == 2);
            Assert.False(TrunkWindow.Contains(Centres()[0], 853.0));
            Assert.All(new[] { 851.5, 853.2 }, f => Assert.True(TrunkWindow.Contains(Centres()[1], f)));

            device.HoldFrequency(system.Frequency);
            await Until(() => Centres().Length == 3 && device.GetState().ParallelChannels?.Length == 1);
            Assert.Equal((system.Frequency, "SCANNING"), (device.GetState().ManualHoldFrequency, device.GetState().Status));
            device.ResumeScan();
            await Until(() => device.GetState().ParallelChannels?.Length == 2);
            Assert.Null(device.GetState().ManualHoldFrequency);
            device.Stop();

            double[] Centres() => !File.Exists(log) ? [] :
                [.. File.ReadAllLines(log).Select(l => l.Split(' ')).Select(a => double.Parse(a[Array.IndexOf(a, "-f") + 1]) / 1e6)];
        }
        finally { Directory.Delete(folder, true); }

        static async Task Until(Func<bool> done)
        {
            var clock = Stopwatch.StartNew();
            while (!done())
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "timed out");
                await Task.Delay(50);
            }
        }
    }
}
