-- Earlier transcribed calls on one channel (same alpha tag and frequency, as in
-- Transmissions/GetFiltered.sql) in [@Since, @Until), newest first, with what their own
-- analysis stored. Context for /v2/transmission; the caller reverses to
-- oldest first. Timestamps are round-trip ("o") UTC strings, so comparison is chronological.
SELECT t.id, t.timestamp, t.transcription, t.sourceID, t.targetID, t.speakerChain, i.callType, i.summary,
       i.incidentStatus, COALESCE(i.address, i.placeName) AS address, i.incidentId
FROM transmissions t
LEFT JOIN transmission_insights i ON i.transmissionId = t.id
WHERE t.alphaTag = @AlphaTag
  AND ABS(t.frequency - @Frequency) < 0.0005
  AND t.timestamp >= @Since
  AND t.timestamp < @Until
  AND t.id != @ExcludeId
  AND t.transcription IS NOT NULL AND TRIM(t.transcription) != ''
ORDER BY t.timestamp DESC
LIMIT @Limit
