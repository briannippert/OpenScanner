-- Headline totals for [@Since, @Until). An emergency (detectedTone EMRG) is counted on
-- its own, not as a tone-out, the same way the call list's filters split them.
SELECT COUNT(*) AS Transmissions,
       COALESCE(SUM(duration), 0) AS AirtimeSeconds,
       COALESCE(MAX(duration), 0) AS LongestSeconds,
       COALESCE(SUM(CASE WHEN transcription IS NOT NULL AND transcription <> '' THEN 1 ELSE 0 END), 0) AS Transcribed,
       COALESCE(SUM(CASE WHEN detectedTone IS NOT NULL AND detectedTone <> '' AND detectedTone <> 'EMRG' THEN 1 ELSE 0 END), 0) AS ToneOuts,
       COALESCE(SUM(CASE WHEN detectedTone = 'EMRG' THEN 1 ELSE 0 END), 0) AS Emergencies,
       COUNT(DISTINCT COALESCE(alphaTag, '') || '|' || frequency) AS ActiveChannels,
       COUNT(DISTINCT targetID) AS ActiveTalkgroups,
       COUNT(DISTINCT sourceID) AS ActiveRadios,
       (SELECT COUNT(DISTINCT COALESCE(i.incidentId, i.transmissionId))
        FROM transmission_insights i JOIN transmissions it ON it.id = i.transmissionId
        WHERE i.isIncident = 1 AND it.timestamp >= @Since AND it.timestamp < @Until) AS Incidents
FROM transmissions
WHERE timestamp >= @Since AND timestamp < @Until
