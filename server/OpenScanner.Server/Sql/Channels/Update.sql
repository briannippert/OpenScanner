UPDATE channels 
SET frequency=@Frequency, license=@License, type=@Type, tone=@Tone, ctcssHz=@CtcssHz,
    alphaTag=@AlphaTag, description=@Description, mode=@Mode, tag=@Tag,
    lat=@Lat, lon=@Lon, range=@Range, avoid=@Avoid,
    dmrSlot=@DmrSlot, dmrColorCode=@DmrColorCode, dmrTalkgroup=@DmrTalkgroup,
    receiver=@Receiver, city=@City, state=@State, bandwidth=@Bandwidth, p25Demodulation=@P25Demodulation, encryptionKeys=@EncryptionKeysJson, groupId=@GroupId, highPriority=@HighPriority
WHERE id=@Id
