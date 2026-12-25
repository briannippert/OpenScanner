-- The latest status of each unit on the given incidents, up to @Until.
SELECT transmissionId, alphaTag, frequency, unit, status, incidentId, timestamp,
       EXISTS (SELECT 1 FROM transmission_insights i WHERE i.incidentId = u.incidentId AND i.service = 'police') AS withPolice
FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY incidentId, alphaTag, unit ORDER BY timestamp DESC, id DESC) AS latest
      FROM unit_statuses
      WHERE incidentId IN @Ids AND timestamp <= @Until) u
WHERE latest = 1
ORDER BY incidentId, unit
