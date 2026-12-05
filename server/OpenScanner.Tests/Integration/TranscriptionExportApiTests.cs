using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests;

public class TranscriptionExportApiTests : IClassFixture<TempDbWebAppFactory>
{
    private readonly TempDbWebAppFactory _factory;

    public TranscriptionExportApiTests(TempDbWebAppFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedAsync(string prefix)
    {
        var db = _factory.Services.GetRequiredService<IDatabase>();
        var t0 = DateTime.UtcNow.AddDays(-1);
        await db.SaveTransmissionAsync(new CallLog($"{prefix}_a", t0.ToString("o"), 154.43, prefix, "Dispatch", null, null, $"{prefix}_a.ogg", 3.2, "Engine 5, respond to \"Main St\"", 1234, 5));
        await db.SaveTransmissionAsync(new CallLog($"{prefix}_b", t0.AddSeconds(1).ToString("o"), 154.43, prefix, "", null, null, $"{prefix}_b.ogg", 1.0));
    }

    [Fact]
    public async Task Export_ReturnsOnlyTranscribedRows_AsCsvAttachment()
    {
        await SeedAsync("ItExportCsv");

        var response = await _factory.CreateClient().GetAsync("/api/transcription/export");
        response.EnsureSuccessStatusCode();

        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        var lines = (await response.Content.ReadAsStringAsync()).TrimStart('﻿').Split("\r\n".ToCharArray(), StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(TranscriptExport.CsvHeader, lines[0]);
        var mine = Assert.Single(lines, l => l.Contains("ItExportCsv"));
        Assert.Contains(",154.4300,", mine);
        Assert.Contains(",3.2,1234,5,\"audio/ItExportCsv_a.ogg\",\"Engine 5, respond to \"\"Main St\"\"\"", mine);
    }

    [Fact]
    public async Task AudioExport_IsAZipWithEveryTransmissionInTheManifest()
    {
        await SeedAsync("ItExportZip");

        var response = await _factory.CreateClient().GetAsync("/api/transcription/export/audio");
        response.EnsureSuccessStatusCode();

        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        using var zip = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        using var reader = new StreamReader(zip.GetEntry(TranscriptExport.ManifestName)!.Open());
        var manifest = await reader.ReadToEndAsync();
        // Untranscribed rows are in the archive too: it is the audio that is exported.
        Assert.Contains("audio/ItExportZip_a.ogg", manifest);
        Assert.Contains("audio/ItExportZip_b.ogg", manifest);
    }
}

public class TranscriptExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"openscanner_export_{Guid.NewGuid():N}");

    public TranscriptExportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static async IAsyncEnumerable<CallLog> Rows(params CallLog[] rows)
    {
        foreach (var row in rows)
        {
            await Task.Yield();
            yield return row;
        }
    }

    [Fact]
    public async Task AudioZip_HoldsTheRecordingsAndSkipsMissingOrEscapingPaths()
    {
        var recordings = Path.Combine(_dir, "recordings");
        Directory.CreateDirectory(Path.Combine(recordings, "2026"));
        await File.WriteAllBytesAsync(Path.Combine(recordings, "one.ogg"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(recordings, "2026", "two.ogg"), [4, 5]);
        await File.WriteAllTextAsync(Path.Combine(_dir, "secret.txt"), "not a recording");
        var rows = new[]
        {
            new CallLog("1", "t1", 154.0, "Fire", "", null, null, "one.ogg", 1, "copy"),
            new CallLog("2", "t2", 154.0, "Fire", "", null, null, "2026/two.ogg", 1),
            new CallLog("3", "t3", 154.0, "Fire", "", null, null, "gone.ogg", 1),
            new CallLog("4", "t4", 154.0, "Fire", "", null, null, "../secret.txt", 1),
            new CallLog("5", "t5", 154.0, "Fire", "", null, null, null, 1),
        };

        var output = new NonSeekableStream();
        var written = await TranscriptExport.WriteAudioZipAsync(output, () => Rows(rows), recordings, CancellationToken.None);

        Assert.Equal(2, written);
        using var zip = new ZipArchive(new MemoryStream(output.ToArray()));
        Assert.Equal(
            new[] { TranscriptExport.ManifestName, "audio/one.ogg", "audio/2026/two.ogg" },
            zip.Entries.Select(e => e.FullName));
        using var two = new MemoryStream();
        await zip.GetEntry("audio/2026/two.ogg")!.Open().CopyToAsync(two);
        Assert.Equal(new byte[] { 4, 5 }, two.ToArray());
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("plain", "\"plain\"")]
    [InlineData("line1\nline2", "\"line1 line2\"")]
    [InlineData("=HYPERLINK(1)", "\"'=HYPERLINK(1)\"")]
    public void Csv_QuotesAndNeutralizesFormulas(string? input, string expected)
    {
        Assert.Equal(expected, TranscriptExport.Csv(input));
    }

    /// <summary>A response body: write-only, forward-only, and no synchronous writes.</summary>
    private sealed class NonSeekableStream : Stream
    {
        private readonly MemoryStream _inner = new();
        public byte[] ToArray() => _inner.ToArray();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous write");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _inner.WriteAsync(buffer, ct);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _inner.WriteAsync(buffer, offset, count, ct);
    }
}
