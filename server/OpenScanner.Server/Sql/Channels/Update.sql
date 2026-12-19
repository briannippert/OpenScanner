UPDATE channels 
SET frequency=@Frequency, license=@License, type=@Type, tone=@Tone, ctcssHz=@CtcssHz,
    alphaTag=@AlphaTag, description=@Description, mode=@Mode, tag=@Tag,
    lat=@Lat, lon=@Lon, range=@Range, avoid=@Avoid,
    dmrSlot=@DmrSlot, dmrColorCode=@DmrColorCode, dmrTalkgroup=@DmrTalkgroup,
    receiver=@Receiver, city=@City, state=@State, bandwidth=@Bandwidth, p25Demodulation=@P25Demodulation,
    p25Phase=@P25Phase, p25Slot=@P25Slot, p25Wacn=@P25Wacn, p25SystemId=@P25SystemId,
    p25Trunking=@P25Trunking, p25Talkgroups=@P25Talkgroups, encryptionKeys=@EncryptionKeysJson, groupId=@GroupId, highPriority=@HighPriority
WHERE id=@Id
