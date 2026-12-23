-- Transmissions by length in [@Since, @Until). MinSeconds is the bucket's lower bound;
-- the bounds must match Database.DurationBuckets.
SELECT CASE WHEN duration < 5 THEN 0
            WHEN duration < 15 THEN 5
            WHEN duration < 30 THEN 15
            WHEN duration < 60 THEN 30
            WHEN duration < 120 THEN 60
            ELSE 120 END AS MinSeconds,
       COUNT(*) AS Count
FROM transmissions
WHERE timestamp >= @Since AND timestamp < @Until AND duration IS NOT NULL
GROUP BY 1
