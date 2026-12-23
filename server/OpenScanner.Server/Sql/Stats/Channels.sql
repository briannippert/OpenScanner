SELECT COALESCE(alphaTag, '') AS AlphaTag, frequency AS Frequency,
       COUNT(*) AS Count, COALESCE(SUM(duration), 0) AS AirtimeSeconds,
       MAX(timestamp) AS LastHeard
FROM transmissions
WHERE timestamp >= @Since AND timestamp < @Until
GROUP BY COALESCE(alphaTag, ''), frequency
ORDER BY Count DESC, AirtimeSeconds DESC
LIMIT @Limit
