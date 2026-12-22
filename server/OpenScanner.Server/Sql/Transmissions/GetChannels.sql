-- Channels heard on one local day. @Start/@End are the day's bounds in round-trip UTC, as in GetFiltered.sql.
SELECT DISTINCT alphaTag, frequency
FROM transmissions
WHERE timestamp >= @Start AND timestamp < @End
ORDER BY alphaTag, frequency
