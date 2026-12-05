-- Transmissions for the export downloads, oldest first. @All = 1 returns every row
-- (the audio archive); otherwise only rows with a transcription (the transcript CSV).
SELECT id, timestamp, frequency, alphaTag, description, audio_path AS AudioPath, duration, transcription, sourceID, targetID
FROM transmissions
WHERE @All = 1 OR (transcription IS NOT NULL AND transcription != '')
ORDER BY timestamp ASC, id ASC
