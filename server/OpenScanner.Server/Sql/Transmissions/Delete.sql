DELETE FROM transmission_insights WHERE transmissionId = @Id;
DELETE FROM unit_statuses WHERE transmissionId = @Id;
UPDATE radio_events SET transmissionId = NULL WHERE transmissionId = @Id;
DELETE FROM transmissions WHERE id = @Id
