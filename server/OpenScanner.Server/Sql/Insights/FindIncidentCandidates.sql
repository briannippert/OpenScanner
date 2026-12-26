-- Incident calls inside a time window that a new call may belong to: those inside a lat/lon box,
-- and those with an address, from any service and channel. A call with an address that could not
-- be located has no incident until another joins it, and would start one under its own id.
-- The caller narrows the box to a true radius and compares addresses and call types.
-- Timestamps are round-trip ("o") UTC strings, so lexicographic comparison is chronological.
SELECT i.transmissionId, COALESCE(i.incidentId, i.transmissionId) AS incidentId, i.service, i.callType, i.address, i.matchedAddress, i.lat, i.lon,
       t.timestamp, t.alphaTag, t.transcription
FROM transmission_insights i
JOIN transmissions t ON t.id = i.transmissionId
WHERE i.isIncident = 1
  AND t.timestamp >= @Since AND t.timestamp <= @Until
  AND i.transmissionId != @ExcludeId
  AND ((i.incidentId IS NOT NULL AND i.lat BETWEEN @MinLat AND @MaxLat AND i.lon BETWEEN @MinLon AND @MaxLon)
       OR i.address IS NOT NULL OR i.matchedAddress IS NOT NULL)
