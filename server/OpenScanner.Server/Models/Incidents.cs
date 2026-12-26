using System.Text.Json.Serialization;

namespace OpenScanner.Server.Models;

/// <summary>
/// The AI analysis of one transmission's transcript, as returned by the remote
/// WhisperServer's <c>/transmission</c> endpoint. Routine chatter (the server returns
/// <c>{}</c>) is stored with <see cref="IsIncident"/> false so it is not re-analyzed.
/// </summary>
public class TransmissionInsight
{
    /// <summary>The transmission this analysis belongs to.</summary>
    public string TransmissionId { get; set; } = string.Empty;
    /// <summary>When the analysis ran (round-trip UTC).</summary>
    public string AnalyzedAt { get; set; } = string.Empty;
    /// <summary>False for routine chatter.</summary>
    public bool IsIncident { get; set; }
    /// <summary>Call type, e.g. fire, medical, traffic_stop.</summary>
    public string? CallType { get; set; }
    /// <summary>police or fire.</summary>
    public string? Service { get; set; }
    /// <summary>One-line summary of the call.</summary>
    public string? Summary { get; set; }
    /// <summary>e.g. dispatched, en_route, on_scene, cleared.</summary>
    public string? IncidentStatus { get; set; }
    /// <summary>Address as spoken.</summary>
    public string? Address { get; set; }
    /// <summary>Business or landmark name.</summary>
    public string? PlaceName { get; set; }
    /// <summary>Cross street, if given.</summary>
    public string? CrossStreet { get; set; }
    /// <summary>City.</summary>
    public string? City { get; set; }
    /// <summary>State.</summary>
    public string? State { get; set; }
    /// <summary>The geocoder's matched address.</summary>
    public string? MatchedAddress { get; set; }
    /// <summary>Incident latitude, when geocoded.</summary>
    public double? Lat { get; set; }
    /// <summary>Incident longitude, when geocoded.</summary>
    public double? Lon { get; set; }
    /// <summary>
    /// Groups transmissions about the same incident: the transmission id of the call that
    /// started the group. Null for routine chatter and for a call without a location that no
    /// other call has been matched to.
    /// </summary>
    public string? IncidentId { get; set; }
    /// <summary>
    /// The earlier call on the same channel that this one continues, as identified by the AI
    /// server's <c>/v2/transmission</c> (always one of the history ids sent). Null under v1.
    /// </summary>
    public string? RelatedCallId { get; set; }
    /// <summary>
    /// Which call the location was spoken in: "transmission", "history" (inherited from the
    /// related call) or null. Reported by <c>/v2/transmission</c>; not stored.
    /// </summary>
    public string? LocationSource { get; set; }
    /// <summary>
    /// Earlier calls that could not be placed until this one said where, from
    /// <c>/v2/transmission</c>: they belong in this call's incident. Not stored.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> EarlierCallIds { get; set; } = [];
}

/// <summary>
/// An earlier transcribed call on a channel, sent as context to <c>/v2/transmission</c>, with
/// the call type and summary its own analysis stored (null when not analyzed yet).
/// </summary>
public class ChannelHistoryCall
{
    public string Id { get; set; } = string.Empty;
    public string Timestamp { get; set; } = string.Empty;
    public string? Transcription { get; set; }
    public int? SourceID { get; set; }
    public int? TargetID { get; set; }
    public string? SpeakerChain { get; set; }
    public string? CallType { get; set; }
    public string? Summary { get; set; }
    public string? IncidentStatus { get; set; }
    public string? Address { get; set; }
    public string? IncidentId { get; set; }
}

/// <summary>An analyzed incident call that is not in an incident yet, though it has a location or a link.</summary>
public class UngroupedIncident
{
    /// <summary>The analyzed transmission.</summary>
    public string TransmissionId { get; set; } = string.Empty;
    /// <summary>The earlier call it continues, if the AI server found one.</summary>
    public string? RelatedCallId { get; set; }
    /// <summary>Channel name.</summary>
    public string? AlphaTag { get; set; }
    /// <summary>Transcript.</summary>
    public string? Transcription { get; set; }
    /// <summary>police or fire.</summary>
    public string? Service { get; set; }
    /// <summary>Call type.</summary>
    public string? CallType { get; set; }
    /// <summary>Address as spoken.</summary>
    public string? Address { get; set; }
    /// <summary>The geocoder's matched address.</summary>
    public string? MatchedAddress { get; set; }
    /// <summary>Incident latitude, when geocoded.</summary>
    public double? Lat { get; set; }
    /// <summary>Incident longitude, when geocoded.</summary>
    public double? Lon { get; set; }
    /// <summary>Transmission start (round-trip UTC).</summary>
    public string Timestamp { get; set; } = string.Empty;
}

/// <summary>An existing incident call that a new call may belong to.</summary>
public class IncidentCandidate
{
    /// <summary>The candidate's transmission.</summary>
    public string TransmissionId { get; set; } = string.Empty;
    /// <summary>The incident group it belongs to.</summary>
    public string IncidentId { get; set; } = string.Empty;
    /// <summary>Channel name.</summary>
    public string? AlphaTag { get; set; }
    /// <summary>Transcript.</summary>
    public string? Transcription { get; set; }
    /// <summary>police or fire.</summary>
    public string? Service { get; set; }
    /// <summary>Call type.</summary>
    public string? CallType { get; set; }
    /// <summary>Address as spoken.</summary>
    public string? Address { get; set; }
    /// <summary>The geocoder's matched address.</summary>
    public string? MatchedAddress { get; set; }
    /// <summary>Incident latitude, when geocoded.</summary>
    public double? Lat { get; set; }
    /// <summary>Incident longitude, when geocoded.</summary>
    public double? Lon { get; set; }
    /// <summary>Transmission start (round-trip UTC).</summary>
    public string Timestamp { get; set; } = string.Empty;
}

/// <summary>A geolocated incident for the map: the insight plus its transmission.</summary>
public class MapCall
{
    /// <summary>Transmission id.</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Transmission start (round-trip UTC).</summary>
    public string Timestamp { get; set; } = string.Empty;
    /// <summary>Frequency in MHz.</summary>
    public double Frequency { get; set; }
    /// <summary>Channel name.</summary>
    public string AlphaTag { get; set; } = string.Empty;
    /// <summary>Recording filename (relative to /audio).</summary>
    [JsonPropertyName("audio_path")]
    public string? AudioPath { get; set; }
    /// <summary>Recording length in seconds.</summary>
    public double? Duration { get; set; }
    /// <summary>Transcript.</summary>
    public string? Transcription { get; set; }
    /// <summary>The fire tone-out heard in the call, or EMRG for a radio emergency.</summary>
    public string? DetectedTone { get; set; }
    /// <summary>Call type.</summary>
    public string? CallType { get; set; }
    /// <summary>police or fire.</summary>
    public string? Service { get; set; }
    /// <summary>Summary.</summary>
    public string? Summary { get; set; }
    /// <summary>Incident status.</summary>
    public string? IncidentStatus { get; set; }
    /// <summary>Address as spoken.</summary>
    public string? Address { get; set; }
    /// <summary>Business or landmark name.</summary>
    public string? PlaceName { get; set; }
    /// <summary>The geocoder's matched address.</summary>
    public string? MatchedAddress { get; set; }
    /// <summary>Incident latitude; null when the call has no location (daily report only).</summary>
    public double? Lat { get; set; }
    /// <summary>Incident longitude; null when the call has no location (daily report only).</summary>
    public double? Lon { get; set; }
    /// <summary>
    /// The incident this call belongs to. Calls sharing it are the same incident and are
    /// shown as one marker.
    /// </summary>
    public string IncidentId { get; set; } = string.Empty;
    /// <summary>The incident's AI summary, when one has been made (2+ calls and a server that supports it).</summary>
    public IncidentSummary? IncidentSummary { get; set; }
}

/// <summary>Filter for <see cref="MapCall"/> queries. <paramref name="LocatedOnly"/> keeps calls with a location (the map).</summary>
public record MapCallFilter(string SinceUtc, string? UntilUtc, IReadOnlyList<string>? CallTypes, string? Service, int Limit, bool LocatedOnly = true);

/// <summary>How often a geocoded address was matched on a channel, for the Whisper prompt.</summary>
public class AddressCount
{
    /// <summary>The geocoder's matched address, e.g. "16 SHEPARD AVE, SALEM, NH, 03079".</summary>
    public string Address { get; set; } = string.Empty;
    /// <summary>How many analyzed calls matched it.</summary>
    public int Count { get; set; }
}

/// <summary>
/// One call of an incident with its stored analysis, sent to <c>/v2/incident/summary</c>.
/// </summary>
public class IncidentCallRow
{
    public string Id { get; set; } = string.Empty;
    public string Timestamp { get; set; } = string.Empty;
    public double Frequency { get; set; }
    public string AlphaTag { get; set; } = string.Empty;
    public string? Transcription { get; set; }
    public int? SourceID { get; set; }
    public int? TargetID { get; set; }
    public string? CallType { get; set; }
    public string? Service { get; set; }
    public string? Summary { get; set; }
    public string? IncidentStatus { get; set; }
    public string? Address { get; set; }
    public string? MatchedAddress { get; set; }
    public string? PlaceName { get; set; }
}

/// <summary>One step of an incident, from <c>/v2/incident/summary</c>.</summary>
public class IncidentTimelineEntry
{
    /// <summary>The transmission this step was taken from.</summary>
    public string CallId { get; set; } = string.Empty;
    /// <summary>When it was said (as returned by the server).</summary>
    public string? Time { get; set; }
    /// <summary>The unit involved, when the call names it or is spoken by it.</summary>
    public string? Unit { get; set; }
    /// <summary>What happened.</summary>
    public string Event { get; set; } = string.Empty;
}

/// <summary>
/// An AI summary of all the calls of one incident, from <c>/v2/incident/summary</c>. The text
/// is stored and shown exactly as returned: the server has already dropped any statement the
/// transmissions do not support.
/// </summary>
public class IncidentSummary
{
    /// <summary>The incident (see <see cref="TransmissionInsight.IncidentId"/>).</summary>
    public string IncidentId { get; set; } = string.Empty;
    /// <summary>A short title.</summary>
    public string? Headline { get; set; }
    /// <summary>One to three sentences.</summary>
    public string? Summary { get; set; }
    /// <summary>The incident's call type.</summary>
    public string? CallType { get; set; }
    /// <summary>The latest incident status supplied: dispatched, en_route, on_scene or cleared.</summary>
    public string? Status { get; set; }
    /// <summary>Units involved, without Dispatch.</summary>
    public List<string> Units { get; set; } = new();
    /// <summary>Each transmission that added information, oldest first.</summary>
    public List<IncidentTimelineEntry> Timeline { get; set; } = new();
    /// <summary>The latest status heard for each fire or EMS unit on the incident; not from the AI summary.</summary>
    public List<IncidentUnit> UnitStatuses { get; set; } = new();
    /// <summary>How many unsupported statements the server dropped.</summary>
    public int Omitted { get; set; }
    /// <summary>How many calls were summarized.</summary>
    public int CallCount { get; set; }
    /// <summary>When the summary was made (round-trip UTC).</summary>
    public string UpdatedAt { get; set; } = string.Empty;
}

/// <summary>What a call said about a unit; no unit means every unit on the incident.</summary>
public sealed record UnitStatus(string? Unit, string Status);

/// <summary>A unit on an incident, its latest status and when that was heard (round-trip UTC).</summary>
public sealed record IncidentUnit(string Unit, string Status, string Since);

/// <summary>A stored unit status.</summary>
public class UnitStatusRow
{
    /// <summary>The call it was heard in.</summary>
    public string TransmissionId { get; set; } = string.Empty;
    /// <summary>Channel name.</summary>
    public string AlphaTag { get; set; } = string.Empty;
    /// <summary>Channel frequency.</summary>
    public double Frequency { get; set; }
    /// <summary>The unit, e.g. "Engine 1".</summary>
    public string Unit { get; set; } = string.Empty;
    /// <summary>dispatched, en_route, on_scene, transporting, at_hospital or available.</summary>
    public string Status { get; set; } = string.Empty;
    /// <summary>The incident it was on, when known.</summary>
    public string? IncidentId { get; set; }
    /// <summary>When it was heard (round-trip UTC).</summary>
    public string Timestamp { get; set; } = string.Empty;
    /// <summary>When the unit was first heard on this incident (round-trip UTC).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? Assigned { get; set; }
    /// <summary>Whether police calls are part of the incident too.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool WithPolice { get; set; }

    internal DateTime AssignedAt => DateTime.TryParse(Assigned ?? Timestamp, System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : DateTime.MinValue;
}
