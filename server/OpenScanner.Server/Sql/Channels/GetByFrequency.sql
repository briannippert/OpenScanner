-- The channel a transmission was heard on. Frequencies are unique; the tolerance absorbs
-- floating-point noise between the stored channel and the recorded transmission.
SELECT id, frequency, license, type, tone, ctcssHz, alphaTag, description, mode, tag, lat, lon, range, avoid, muted, dmrSlot, dmrColorCode, dmrTalkgroup, sdrDeviceId, receiver, city, state, bandwidth, p25Demodulation, p25Phase, p25Slot, p25Wacn, p25SystemId, p25Trunking, p25Talkgroups, encryptionKeys AS encryptionKeysJson, highPriority, groupId, COALESCE((SELECT avoid FROM scan_groups WHERE id = channels.groupId), 0) AS groupAvoid
FROM channels
WHERE ABS(frequency - @Frequency) < 0.0001
LIMIT 1
