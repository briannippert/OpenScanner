using System.IO.Compression;
using OpenScanner.Server.Services.LocalStations;

namespace OpenScanner.Tests.Services.LocalStations;

public class FccArchiveTests
{
    [Fact]
    public void VoiceScanIgnoresUnsupportedAndDataOnlyEmissions()
    {
        Assert.Empty(FccArchive.SupportedModes(["8K10F1D", "7K60FXD", "4K00F1E"], requireVoice: true));
        Assert.Equal(new[] { "DMR", "P25" },
            FccArchive.SupportedModes(["7K60FXE", "8K10F1E", "4K00F1E"], requireVoice: true));
    }

    [Fact]
    public void FindsActiveNearbyFixedSitesAndJoinsTheirFrequencies()
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
        {
            void Add(string name, string content) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(content); }
            var site = new string[27]; Array.Fill(site, "");
            site[0] = "LO"; site[1] = "1"; site[4] = "TEST1"; site[6] = "F"; site[8] = "1"; site[12] = "Town"; site[14] = "PA";
            site[19] = "40"; site[20] = "0"; site[21] = "0"; site[22] = "N"; site[23] = "75"; site[24] = "0"; site[25] = "0"; site[26] = "W";
            Add("LO.dat", string.Join('|', site));
            Add("HD.dat", "HD|1|||TEST1|A\n");
            Add("EN.dat", "EN|1|||TEST1|L||Town Fire\n");
            Add("EM.dat", "EM|1|||TEST1|1|1|155.25000000||11K2F3E\n");
            Add("FR.dat", "FR|1|||TEST1||1|1|FB||155.25000000\nFR|1|||TEST1||2|1|FB||156.00000000\n");
        }
        file.Position = 0;
        var station = Assert.Single(FccArchive.Find(file, 40, -75, 10));
        Assert.Equal("Town Fire", station.Licensee);
        Assert.Equal(155.25, station.Frequency);
        Assert.Equal("NFM", station.Mode);
        Assert.Null(FccArchive.InferMode(["11K2F3E", "8K10F1E"]));
        Assert.Equal("P25", FccArchive.InferMode(["8K10F1E"]));
        Assert.Equal("DMR", FccArchive.InferMode(["7K60FXE"]));
        file.Position = 0;
        Assert.Empty(FccArchive.Find(file, 41, -75, 10));
    }
}
