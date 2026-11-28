-- The most recent transcribed calls of one incident, newest first, with their stored analysis.
SELECT t.id, t.timestamp, t.frequency, t.alphaTag, t.transcription, t.sourceID, t.targetID,
       i.callType, i.service, i.summary, i.incidentStatus, i.address, i.matchedAddress, i.placeName
FROM transmission_insights i
JOIN transmissions t ON t.id = i.transmissionId
WHERE i.incidentId = @IncidentId
  AND t.transcription IS NOT NULL AND TRIM(t.transcription) != ''
ORDER BY t.timestamp DESC, t.id DESC
LIMIT @Limit
