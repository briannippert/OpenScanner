-- Transmissions and airtime per UTC hour in [@Since, @Until). Timestamps are round-trip
-- ("o") UTC strings, so the first 13 characters are the hour. Empty hours are omitted.
SELECT substr(timestamp, 1, 13) || ':00:00Z' AS Hour, COUNT(*) AS Count,
       COALESCE(SUM(duration), 0) AS AirtimeSeconds
FROM transmissions
WHERE timestamp >= @Since AND timestamp < @Until
GROUP BY substr(timestamp, 1, 13)
ORDER BY 1
