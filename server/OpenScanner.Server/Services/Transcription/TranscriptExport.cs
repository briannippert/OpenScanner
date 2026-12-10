using System.Globalization;
using System.IO.Compression;
using System.Text;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// Writes the export downloads: a CSV of transmissions, and a ZIP of the raw
/// recordings with that CSV inside. Both stream row by row, so a large history
/// never has to fit in memory or on disk.
/// </summary>
public static class TranscriptExport
{
    /// <summary>The CSV header row.</summary>
    public const string CsvHeader =
        "timestamp_utc,frequency_mhz,channel,description,duration_s,source_id,target_id,audio_file,transcription";

    /// <summary>Name of the CSV inside the audio archive.</summary>
    public const string ManifestName = "transmissions.csv";

    /// <summary>Folder inside the audio archive that holds the recordings.</summary>
    public const string AudioFolder = "audio/";

    /// <summary>Writes <paramref name="rows"/> as CSV, header first.</summary>
    public static async Task WriteCsvAsync(TextWriter writer, IAsyncEnumerable<CallLog> rows, CancellationToken ct)
    {
        await writer.WriteLineAsync(CsvHeader.AsMemory(), ct);
        await foreach (var row in rows.WithCancellation(ct))
        {
            await writer.WriteLineAsync(CsvRow(row).AsMemory(), ct);
        }
    }

    /// <summary>
    /// Writes a ZIP holding <see cref="ManifestName"/> (one CSV row per transmission)
    /// and every recording that still exists under <c>audio/</c>. Audio is stored, not
    /// recompressed: it is already compressed and deflating it again only costs CPU.
    /// </summary>
    /// <param name="output">Where the ZIP goes; need not be seekable.</param>
    /// <param name="rows">Called once per pass (manifest, then audio) for the rows to export.</param>
    /// <param name="recordingsDir">Directory the rows' audio paths are relative to.</param>
    /// <param name="ct">Cancels the export.</param>
    /// <returns>How many audio files were written.</returns>
    public static async Task<int> WriteAudioZipAsync(Stream output, Func<IAsyncEnumerable<CallLog>> rows, string recordingsDir, CancellationToken ct)
    {
        var root = Path.GetFullPath(recordingsDir);
        var written = 0;
        // .NET's ZIP writer still writes each entry's data descriptor synchronously when the
        // output can't seek, and Kestrel refuses synchronous writes; this holds those bytes
        // until the next async write.
        var body = new SyncWriteBuffer(output);
        await using (var zip = await ZipArchive.CreateAsync(body, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct))
        {
            var manifest = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
            await using (var entryStream = await manifest.OpenAsync(ct))
            await using (var writer = new StreamWriter(entryStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
            {
                await WriteCsvAsync(writer, rows(), ct);
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            await foreach (var row in rows().WithCancellation(ct))
            {
                var source = ResolveAudio(root, row.AudioPath);
                if (source == null || !seen.Add(source) || !File.Exists(source)) continue;

                var entry = zip.CreateEntry(AudioFolder + Path.GetRelativePath(root, source).Replace('\\', '/'), CompressionLevel.NoCompression);
                entry.LastWriteTime = File.GetLastWriteTime(source);
                await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
                await using var entryStream = await entry.OpenAsync(ct);
                await input.CopyToAsync(entryStream, ct);
                written++;
            }
        }
        await body.FlushAsync(ct);
        return written;
    }

    /// <summary>
    /// The full path of a row's recording, or null when it has none or the stored path
    /// would point outside the recordings directory.
    /// </summary>
    internal static string? ResolveAudio(string root, string? audioPath)
    {
        if (string.IsNullOrWhiteSpace(audioPath)) return null;
        var full = Path.GetFullPath(Path.Combine(root, audioPath));
        return full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    /// <summary>
    /// Passes async writes through, but buffers synchronous ones (only the ZIP writer's
    /// few-byte data descriptors) and sends them ahead of the next async write or flush.
    /// </summary>
    private sealed class SyncWriteBuffer(Stream inner) : Stream
    {
        private readonly MemoryStream _pending = new();
        private long _position;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _pending.Write(buffer);
            _position += buffer.Length;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            await DrainAsync(ct);
            await inner.WriteAsync(buffer, ct);
            _position += buffer.Length;
        }

        public override async Task FlushAsync(CancellationToken ct)
        {
            await DrainAsync(ct);
            await inner.FlushAsync(ct);
        }

        // Nothing to do synchronously: pending bytes go out on the next async call.
        public override void Flush() { }

        private async ValueTask DrainAsync(CancellationToken ct)
        {
            if (_pending.Length == 0) return;
            await inner.WriteAsync(_pending.GetBuffer().AsMemory(0, (int)_pending.Length), ct);
            _pending.SetLength(0);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static string CsvRow(CallLog row) => string.Join(',',
        Csv(row.Timestamp),
        row.Frequency.ToString("0.0000", CultureInfo.InvariantCulture),
        Csv(row.AlphaTag),
        Csv(row.Description),
        row.Duration?.ToString("0.0", CultureInfo.InvariantCulture) ?? "",
        row.SourceID?.ToString(CultureInfo.InvariantCulture) ?? "",
        row.TargetID?.ToString(CultureInfo.InvariantCulture) ?? "",
        Csv(string.IsNullOrWhiteSpace(row.AudioPath) ? null : AudioFolder + row.AudioPath.Replace('\\', '/')),
        Csv(row.Transcription));

    /// <summary>
    /// Quotes a CSV text field (RFC 4180) and neutralizes leading formula characters
    /// so a spreadsheet won't evaluate transcribed text as a formula.
    /// </summary>
    internal static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var v = value.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        if (v[0] is '=' or '+' or '-' or '@' or '\t') v = "'" + v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }
}
