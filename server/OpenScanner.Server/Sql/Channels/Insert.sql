INSERT INTO channels (frequency, license, type, tone, alphaTag, description, mode, tag, lat, lon, range, avoid, dmrSlot, dmrColorCode, dmrTalkgroup, sdrDeviceId, receiver, city, state, bandwidth, encryptionKeys, highPriority, groupId)
VALUES (@Frequency, @License, @Type, @Tone, @AlphaTag, @Description, @Mode, @Tag, @Lat, @Lon, @Range, @Avoid, @DmrSlot, @DmrColorCode, @DmrTalkgroup, @SdrDeviceId, @Receiver, @City, @State, @Bandwidth, @EncryptionKeysJson, @HighPriority, @GroupId)
RETURNING id
