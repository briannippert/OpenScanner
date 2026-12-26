-- Incident calls for the map, the incident board and the daily report. Timestamps are round-trip ("o") UTC
-- strings, so lexicographic comparison is chronological. The location, callType and
-- service filters are appended by Database.GetMapCallsAsync when set.
SELECT t.id, t.timestamp, t.frequency, t.alphaTag, t.audio_path AS AudioPath, t.duration, t.transcription, t.detectedTone,
       i.callType, i.service, i.summary, i.incidentStatus, i.address, i.placeName, i.matchedAddress, i.lat, i.lon,
       COALESCE(i.incidentId, i.transmissionId) AS incidentId
FROM transmission_insights i
JOIN transmissions t ON t.id = i.transmissionId
WHERE i.isIncident = 1
  AND t.timestamp >= @Since
  AND (@Until IS NULL OR t.timestamp < @Until)
