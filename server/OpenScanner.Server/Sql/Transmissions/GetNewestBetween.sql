-- The newest timestamp in [@Start, @End); a null bound is open. One index lookup.
SELECT MAX(timestamp) FROM transmissions WHERE timestamp >= COALESCE(@Start, '') AND timestamp < COALESCE(@End, '~')
