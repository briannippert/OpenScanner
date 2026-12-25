-- The latest status of each unit on a channel, with when it was first heard on that incident.
SELECT transmissionId, alphaTag, frequency, unit, status, incidentId, timestamp,
       (SELECT MIN(f.timestamp) FROM unit_statuses f
        WHERE f.unit = u.unit AND f.incidentId = u.incidentId AND f.timestamp >= @Since) AS assigned
FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY unit ORDER BY timestamp DESC, id DESC) AS latest
      FROM unit_statuses
      WHERE alphaTag = @AlphaTag AND ABS(frequency - @Frequency) < 0.0005
        AND timestamp >= @Since AND timestamp <= @Until) u
WHERE latest = 1
ORDER BY unit
