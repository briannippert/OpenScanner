-- How often each geocoded address was matched on one channel (same alpha tag and frequency,
-- as in GetChannelHistory.sql) since @Since. The caller reduces addresses to streets for the
-- channel's Whisper prompt.
SELECT i.matchedAddress AS Address, COUNT(*) AS Count
FROM transmission_insights i
JOIN transmissions t ON t.id = i.transmissionId
WHERE t.alphaTag = @AlphaTag
  AND ABS(t.frequency - @Frequency) < 0.0005
  AND t.timestamp >= @Since
  AND i.matchedAddress IS NOT NULL AND TRIM(i.matchedAddress) != ''
GROUP BY i.matchedAddress
