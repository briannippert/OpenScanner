using System.Globalization;
using System.Text.Json;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Devices.Dm1701;

/// <summary>A channel as stored on the radio.</summary>
/// <param name="Position">Its position in the zone.</param>
/// <param name="Channel">The channel as OpenScanner describes it.</param>
/// <param name="Number">Its number on the radio.</param>
public record ZoneChannel(int Position, Channel Channel, int Number = 0);

/// <summary>
/// Makes OpenScanner's channel list match the radio's zone. What the radio knows (frequency, name, mode, tone) comes
/// from the radio; what only OpenScanner knows (description, tag, location, avoid) is kept, also while another zone is
/// in use. Channels that an SDR listens to are left alone.
/// </summary>
public class Dm1701ChannelSync
{
    private const string NotesSetting = "Dm1701ChannelNotes";
    private const double SameFrequencyMhz = 0.00005;

    private readonly IDatabase _db;

    /// <summary>Initializes a new instance of the <see cref="Dm1701ChannelSync"/> class.</summary>
    public Dm1701ChannelSync(IDatabase db) => _db = db;

    private record Notes(string Description, string Tag, string License, string? City, string? State, double? Lat, double? Lon, double? Range, bool Avoid, int? GroupId = null, bool Muted = false);

    internal static async Task ClearSavedMutesAsync(IDatabase db)
    {
        var saved = await db.GetSettingAsync(NotesSetting);
        if (saved == null) return;
        var notes = JsonSerializer.Deserialize<Dictionary<string, Notes>>(saved);
        if (notes == null || !notes.Values.Any(n => n.Muted)) return;
        await db.SetSettingAsync(NotesSetting, JsonSerializer.Serialize(
            notes.ToDictionary(pair => pair.Key, pair => pair.Value with { Muted = false })));
    }

    /// <summary>Whether two frequencies in MHz are the same channel.</summary>
    internal static bool SameFrequency(double a, double b) => Math.Abs(a - b) < SameFrequencyMhz;

    /// <summary>Replaces the radio's channels in the list with a zone's.</summary>
    public async Task ApplyAsync(IReadOnlyList<ZoneChannel> zone)
    {
        var existing = (await _db.GetAllChannelsAsync()).ToList();
        var saved = await _db.GetSettingAsync(NotesSetting);
        var notes = (saved == null ? null : JsonSerializer.Deserialize<Dictionary<string, Notes>>(saved)) ?? new();
        foreach (var c in existing.Where(c => c.IsOnRadio))
            notes[Key(c.Frequency)] = new Notes(c.Description, c.Tag, c.License, c.City, c.State, c.Lat, c.Lon, c.Range, c.Avoid, c.GroupId, c.Muted);
        await _db.SetSettingAsync(NotesSetting, JsonSerializer.Serialize(notes));

        // The channels table holds one channel per frequency: the SDR's if it has one, else the zone's first.
        var wanted = zone.Select(z => z.Channel).DistinctBy(c => Key(c.Frequency))
            .Where(c => !existing.Any(e => !e.IsOnRadio && SameFrequency(e.Frequency, c.Frequency))).ToList();

        foreach (var gone in existing.Where(e => e.IsOnRadio && !wanted.Any(w => SameFrequency(w.Frequency, e.Frequency))))
            await _db.DeleteChannelAsync(gone.Id!.Value);

        foreach (var c in wanted)
        {
            c.Receiver = Channel.OnDm1701;
            if (notes.TryGetValue(Key(c.Frequency), out var n))
            {
                (c.Description, c.Tag, c.License, c.City, c.State) = (n.Description, n.Tag, n.License, n.City, n.State);
                (c.Lat, c.Lon, c.Range, c.Avoid, c.Muted) = (n.Lat, n.Lon, n.Range, n.Avoid, n.Muted);
                c.GroupId = n.GroupId;
            }

            if (existing.FirstOrDefault(e => SameFrequency(e.Frequency, c.Frequency)) is { } row)
            {
                c.Id = row.Id;
                c.EncryptionKeys = row.EncryptionKeys;      // for when an SDR listens to it again
                await _db.UpdateChannelAsync(c);
            }
            else
            {
                c.Id = await _db.AddChannelAsync(c);
            }
        }
    }

    private static string Key(double mhz) => mhz.ToString("F4", CultureInfo.InvariantCulture);

    /// <summary>Builds a channel from the radio's <c>core</c> and <c>channel</c> views.</summary>
    internal static Channel FromViews(JsonElement core, JsonElement channel)
    {
        var wide = Text(channel, "ch.bw") == "25k";
        var mode = Text(core, "mode");
        var result = new Channel(
            frequency: core.GetProperty("rx_hz").GetInt64() / 1e6,
            alphaTag: Text(core, "channel_name"),
            description: "",
            mode: mode switch { "fm" => wide ? "FM" : "NFM", _ => mode.ToUpperInvariant() });

        if (mode == "fm")
        {
            result.Bandwidth = wide ? "wide" : "narrow";
            result.Tone = ToneLabel(Text(channel, "ch.rx_tone"));
        }
        else if (mode == "dmr")
        {
            result.DmrSlot = channel.GetProperty("ch.timeslot").GetInt32();
            result.DmrColorCode = channel.GetProperty("ch.color_code").GetInt32();
        }
        return result;
    }

    /// <summary>The radio's "type:value" tone as a label: CTCSS comes in tenths of a hertz, a DCS code as its octal digits' value.</summary>
    internal static string ToneLabel(string tone)
    {
        var parts = tone.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[1], out var value)) return "";
        return parts[0] switch
        {
            "ctcss" => (value / 10.0).ToString("F1", CultureInfo.InvariantCulture),
            "dcs" => "D" + Convert.ToString(value, 8).PadLeft(3, '0'),
            "dcs_inv" => "D" + Convert.ToString(value, 8).PadLeft(3, '0') + "I",
            _ => "",
        };
    }

    // The views send whole numbers as JSON numbers, also for a channel whose name is just digits.
    internal static string Text(JsonElement view, string key) =>
        view.TryGetProperty(key, out var v) ? v.ToString() : "";
}
