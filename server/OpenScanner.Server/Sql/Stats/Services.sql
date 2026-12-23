-- Transmissions by the service the AI analysis assigned (fire, police, ...) in [@Since, @Until).
SELECT i.service AS Name, COUNT(*) AS Count
FROM transmissions t
JOIN transmission_insights i ON i.transmissionId = t.id
WHERE t.timestamp >= @Since AND t.timestamp < @Until AND i.service IS NOT NULL AND i.service <> ''
GROUP BY i.service
ORDER BY Count DESC, Name
LIMIT @Limit
