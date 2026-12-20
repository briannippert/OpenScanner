-- Incident calls that belong in a group but have none, oldest first: located calls saved before
-- incident grouping existed, and calls linked to an earlier incident call that had no location.
SELECT i.transmissionId, i.relatedCallId, i.service, i.callType, i.address, i.matchedAddress, i.lat, i.lon,
       t.timestamp, t.alphaTag, t.transcription
FROM transmission_insights i
JOIN transmissions t ON t.id = i.transmissionId
LEFT JOIN transmission_insights r ON r.transmissionId = i.relatedCallId AND r.isIncident = 1
WHERE i.isIncident = 1
  AND i.incidentId IS NULL
  AND ((i.lat IS NOT NULL AND i.lon IS NOT NULL) OR r.transmissionId IS NOT NULL)
ORDER BY t.timestamp ASC
