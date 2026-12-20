-- Calls already in an incident, inside a time window, that a new call may belong to: those
-- inside a lat/lon box (from any service), and those with an address on the same channel.
-- The caller narrows the box to a true radius and compares addresses and call types.
-- Timestamps are round-trip ("o") UTC strings, so lexicographic comparison is chronological.
SELECT i.transmissionId, i.incidentId, i.service, i.callType, i.address, i.matchedAddress, i.lat, i.lon,
       t.timestamp, t.alphaTag, t.transcription
FROM transmission_insights i
JOIN transmissions t ON t.id = i.transmissionId
WHERE i.isIncident = 1
  AND i.incidentId IS NOT NULL
  AND t.timestamp >= @Since AND t.timestamp <= @Until
  AND i.transmissionId != @ExcludeId
  AND ((i.lat BETWEEN @MinLat AND @MaxLat AND i.lon BETWEEN @MinLon AND @MaxLon)
       OR (t.alphaTag = @AlphaTag AND i.address IS NOT NULL))
