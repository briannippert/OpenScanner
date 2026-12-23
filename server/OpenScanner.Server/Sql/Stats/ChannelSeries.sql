-- Transmissions per UTC hour for the @ChannelLimit busiest channels in [@Since, @Until),
-- for the per-channel chart and the sparklines. Ranked the same way as Channels.sql.
-- MATERIALIZED matters: without it SQLite 3.53 re-runs the ranking for every transmission
-- in the window, which takes minutes on a busy scanner.
WITH top AS MATERIALIZED (
    SELECT COALESCE(alphaTag, '') AS AlphaTag, frequency AS Frequency
    FROM transmissions
    WHERE timestamp >= @Since AND timestamp < @Until
    GROUP BY COALESCE(alphaTag, ''), frequency
    ORDER BY COUNT(*) DESC, COALESCE(SUM(duration), 0) DESC
    LIMIT @ChannelLimit
)
SELECT top.AlphaTag, top.Frequency, substr(t.timestamp, 1, 13) || ':00:00Z' AS Hour, COUNT(*) AS Count
FROM transmissions t
JOIN top ON COALESCE(t.alphaTag, '') = top.AlphaTag AND t.frequency = top.Frequency
WHERE t.timestamp >= @Since AND t.timestamp < @Until
GROUP BY top.AlphaTag, top.Frequency, substr(t.timestamp, 1, 13)
ORDER BY 3
