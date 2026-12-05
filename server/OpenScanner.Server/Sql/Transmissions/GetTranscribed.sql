-- Every transmission with a transcription, oldest first, for the transcription export.
SELECT id, timestamp, frequency, alphaTag, description, duration, transcription, sourceID, targetID
FROM transmissions
WHERE transcription IS NOT NULL AND transcription != ''
ORDER BY timestamp ASC, id ASC
