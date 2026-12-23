-- Incidents by call type in [@Since, @Until). Calls about one incident share an
-- incidentId, so each incident counts once (under its first call's type).
WITH incidents AS (
    SELECT COALESCE(i.incidentId, i.transmissionId) AS Incident, MIN(t.timestamp || '|' || i.callType) AS First
    FROM transmissions t
    JOIN transmission_insights i ON i.transmissionId = t.id
    WHERE t.timestamp >= @Since AND t.timestamp < @Until AND i.isIncident = 1
      AND i.callType IS NOT NULL AND i.callType <> ''
    GROUP BY COALESCE(i.incidentId, i.transmissionId)
)
SELECT substr(First, instr(First, '|') + 1) AS Name, COUNT(*) AS Count
FROM incidents
GROUP BY Name
ORDER BY Count DESC, Name
LIMIT @Limit
