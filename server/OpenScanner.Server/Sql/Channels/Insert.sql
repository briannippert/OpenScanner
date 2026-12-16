INSERT INTO channels (frequency, license, type, tone, ctcssHz, alphaTag, description, mode, tag, lat, lon, range, avoid, muted, dmrSlot, dmrColorCode, dmrTalkgroup, sdrDeviceId, receiver, city, state, bandwidth, p25Demodulation, encryptionKeys, highPriority, groupId)
VALUES (@Frequency, @License, @Type, @Tone, @CtcssHz, @AlphaTag, @Description, @Mode, @Tag, @Lat, @Lon, @Range, @Avoid, @Muted, @DmrSlot, @DmrColorCode, @DmrTalkgroup, @SdrDeviceId, @Receiver, @City, @State, @Bandwidth, @P25Demodulation, @EncryptionKeysJson, @HighPriority, @GroupId)
RETURNING id
