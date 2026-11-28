-- Transcribed transmissions with no AI analysis yet, newest first. @Since (round-trip UTC,
-- optional) limits it to recent calls.
SELECT t.id, t.timestamp, t.frequency, t.alphaTag, t.description, t.audio_path AS AudioPath, t.duration, t.transcription,
       t.sourceID, t.targetID, t.speakerChain
FROM transmissions t
LEFT JOIN transmission_insights i ON i.transmissionId = t.id
WHERE i.transmissionId IS NULL
  AND t.transcription IS NOT NULL AND t.transcription != ''
  AND (@Since IS NULL OR t.timestamp >= @Since)
ORDER BY t.timestamp DESC
LIMIT @Limit
