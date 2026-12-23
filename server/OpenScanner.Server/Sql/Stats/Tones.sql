SELECT detectedTone AS Name, COUNT(*) AS Count
FROM transmissions
WHERE timestamp >= @Since AND timestamp < @Until AND detectedTone IS NOT NULL AND detectedTone <> '' AND detectedTone <> 'EMRG'
GROUP BY detectedTone
ORDER BY Count DESC, Name
LIMIT @Limit
