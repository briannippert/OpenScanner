-- Transcribed calls of one incident with their stored analysis, newest first: the first two,
-- which say what was reported and where, and the most recent, up to @Limit in all.
WITH calls AS (
    SELECT t.id, t.timestamp, t.frequency, t.alphaTag, t.transcription, t.sourceID, t.targetID,
           i.callType, i.service, i.summary, i.incidentStatus, i.address, i.matchedAddress, i.placeName,
           ROW_NUMBER() OVER (ORDER BY t.timestamp, t.id) AS first,
           ROW_NUMBER() OVER (ORDER BY t.timestamp DESC, t.id DESC) AS last
    FROM transmission_insights i
    JOIN transmissions t ON t.id = i.transmissionId
    WHERE i.incidentId = @IncidentId
      AND t.transcription IS NOT NULL AND TRIM(t.transcription) != ''
)
SELECT id, timestamp, frequency, alphaTag, transcription, sourceID, targetID,
       callType, service, summary, incidentStatus, address, matchedAddress, placeName
FROM calls
WHERE first <= 2 OR last <= @Limit - 2
ORDER BY last
LIMIT @Limit
