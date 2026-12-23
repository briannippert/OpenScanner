using System.Text.Json.Serialization;

namespace OpenScanner.Server.Models;

/// <summary>
/// Number of transmissions in one hour, for the activity heatmap.
/// </summary>
public class ActivityBucket
{
    /// <summary>Start of the hour, UTC (ISO 8601, e.g. 2026-11-11T20:00:00Z).</summary>
    public string Hour { get; set; } = string.Empty;

    /// <summary>Number of transmissions that started in that hour.</summary>
    public int Count { get; set; }
}

/// <summary>
/// Aggregate statistics over a window of transmissions, for the statistics page.
/// </summary>
public class TransmissionStats
{
    /// <summary>Length of the window in days, rounded up for a custom range.</summary>
    public int Days { get; set; }

    /// <summary>Start of the window, UTC (ISO 8601). Set by the controller.</summary>
    public string From { get; set; } = string.Empty;

    /// <summary>End of the window (exclusive), UTC (ISO 8601). Set by the controller.</summary>
    public string To { get; set; } = string.Empty;

    /// <summary>Headline totals for the window.</summary>
    public StatsSummary Summary { get; set; } = new();

    /// <summary>
    /// The same totals for the window of the same length just before this one, for the
    /// change shown on each tile. Only with <c>detail</c>.
    /// </summary>
    public StatsSummary? Previous { get; set; }

    /// <summary>Transmissions and airtime per UTC hour; empty hours are omitted. Only with <c>detail</c>.</summary>
    public List<StatsHour> Series { get; set; } = new();

    /// <summary>The same as <see cref="Series"/> for the window before this one. Only with <c>detail</c>.</summary>
    public List<StatsHour> PreviousSeries { get; set; } = new();

    /// <summary>Transmissions per UTC hour for each of the busiest channels. Only with <c>detail</c>.</summary>
    public List<ChannelHour> ChannelSeries { get; set; } = new();

    /// <summary>Transmissions by length, every bucket present, shortest first. Only with <c>detail</c>.</summary>
    public List<DurationBucket> Durations { get; set; } = new();

    /// <summary>Transmissions by service from the AI analysis, most first. Only with <c>detail</c>.</summary>
    public List<NamedCount> Services { get; set; } = new();

    /// <summary>Incidents by call type from the AI analysis, most first. Only with <c>detail</c>.</summary>
    public List<NamedCount> CallTypes { get; set; } = new();

    /// <summary>Busiest channels, most transmissions first.</summary>
    public List<ChannelStat> Channels { get; set; } = new();

    /// <summary>Busiest talkgroups (per channel), most transmissions first.</summary>
    public List<RadioIdStat> Talkgroups { get; set; } = new();

    /// <summary>Most active source radios (per channel), most transmissions first.</summary>
    public List<RadioIdStat> Sources { get; set; } = new();

    /// <summary>Fire tone-outs by tone set, most frequent first.</summary>
    public List<ToneStat> Tones { get; set; } = new();
}

/// <summary>Headline totals for a window of transmissions.</summary>
public class StatsSummary
{
    /// <summary>Number of transmissions recorded.</summary>
    public int Transmissions { get; set; }
    /// <summary>Total recorded audio, in seconds.</summary>
    public double AirtimeSeconds { get; set; }
    /// <summary>Longest single transmission, in seconds.</summary>
    public double LongestSeconds { get; set; }
    /// <summary>Transmissions that have a transcript.</summary>
    public int Transcribed { get; set; }
    /// <summary>Transmissions that followed a detected fire tone-out (emergencies not included).</summary>
    public int ToneOuts { get; set; }
    /// <summary>Transmissions flagged as a radio emergency (detected tone EMRG).</summary>
    public int Emergencies { get; set; }
    /// <summary>Distinct channels that had at least one transmission.</summary>
    public int ActiveChannels { get; set; }
    /// <summary>Distinct talkgroup IDs heard.</summary>
    public int ActiveTalkgroups { get; set; }
    /// <summary>Distinct source radio IDs heard.</summary>
    public int ActiveRadios { get; set; }
    /// <summary>Distinct incidents the AI analysis found (calls about one incident count once).</summary>
    public int Incidents { get; set; }
}

/// <summary>Activity in one UTC hour.</summary>
public class StatsHour
{
    /// <summary>Start of the hour, UTC (ISO 8601, e.g. 2026-11-11T20:00:00Z).</summary>
    public string Hour { get; set; } = string.Empty;
    /// <summary>Number of transmissions that started in that hour.</summary>
    public int Count { get; set; }
    /// <summary>Recorded audio from those transmissions, in seconds.</summary>
    public double AirtimeSeconds { get; set; }
}

/// <summary>Transmissions on one channel in one UTC hour.</summary>
public class ChannelHour
{
    /// <summary>Channel name at the time of recording (may be empty).</summary>
    public string AlphaTag { get; set; } = string.Empty;
    /// <summary>Frequency in MHz.</summary>
    public double Frequency { get; set; }
    /// <summary>Start of the hour, UTC (ISO 8601).</summary>
    public string Hour { get; set; } = string.Empty;
    /// <summary>Number of transmissions.</summary>
    public int Count { get; set; }
}

/// <summary>Transmissions whose length falls in [MinSeconds, MaxSeconds).</summary>
public class DurationBucket
{
    /// <summary>Lower bound in seconds (inclusive).</summary>
    public int MinSeconds { get; set; }
    /// <summary>Upper bound in seconds (exclusive); null for the last, open-ended bucket.</summary>
    public int? MaxSeconds { get; set; }
    /// <summary>Number of transmissions.</summary>
    public int Count { get; set; }
}

/// <summary>A name and how many times it occurred.</summary>
public class NamedCount
{
    /// <summary>The name (a service or call type, as the analysis returned it).</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>How many.</summary>
    public int Count { get; set; }
}

/// <summary>Activity on one channel.</summary>
public class ChannelStat
{
    /// <summary>Channel name at the time of recording (may be empty).</summary>
    public string AlphaTag { get; set; } = string.Empty;
    /// <summary>Frequency in MHz.</summary>
    public double Frequency { get; set; }
    /// <summary>Number of transmissions.</summary>
    public int Count { get; set; }
    /// <summary>Total recorded audio, in seconds.</summary>
    public double AirtimeSeconds { get; set; }
    /// <summary>Timestamp of the channel's latest transmission in the window, as stored (ISO 8601 UTC).</summary>
    public string? LastHeard { get; set; }
}

/// <summary>Activity for one talkgroup or source radio on one channel.</summary>
public class RadioIdStat
{
    /// <summary>Channel name the ID was heard on (aliases are per channel).</summary>
    public string AlphaTag { get; set; } = string.Empty;
    /// <summary>Frequency in MHz.</summary>
    public double Frequency { get; set; }
    /// <summary>The talkgroup or source radio ID.</summary>
    public long Id { get; set; }
    /// <summary>Number of transmissions.</summary>
    public int Count { get; set; }
    /// <summary>Total recorded audio, in seconds.</summary>
    public double AirtimeSeconds { get; set; }
}

/// <summary>How often one fire tone set was detected.</summary>
public class ToneStat
{
    /// <summary>Tone set name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Number of tone-outs.</summary>
    public int Count { get; set; }
}
