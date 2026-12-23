# Off-air test captures

Real transmissions recorded with an RTL-SDR (R820T) on 2026-11-27 (P25, DMR), 2026-12-05 (NFM) and 2026-12-06 (encrypted DMR).
They are used by `OpenScanner.Tests/Decoders/OffAirDecodeTests*.cs` and `OffAirAnalogTests.cs`.

| File | Signal |
|---|---|
| `p25_nac113_tg1.iq.u8` | P25 Phase 1 conventional, NAC 113 (0x071), TG 1, source 12345678. One full call: HDU, 10 LDU1/LDU2 pairs, TDU. 5.5 s. |
| `dmr_simplex_ts1_cc9_tg763901.iq.u8` | DMR simplex (MS/direct mode), TS1, CC 9, TG 763901, source 12345678. One full call: VLC header, 12 voice superframes, TLC terminator. 5.7 s. |
| `nfm_ctcss1365_mdc8521.iq.u8` | Narrowband analog FM with a 136.5 Hz CTCSS tone and an MDC1200 PTT pre-ID (unit 8521, op 0x01, arg 0x80). 0.5 s of noise, a 5.6 s call, 0.5 s of noise. 6.66 s. |
| `dmr_simplex_aes256_kid2.iq.u8` | Encrypted DMR simplex, AES-256, key ID 2, TS1, CC 9, TG 763901, source 7654321. The first 7 s of a longer call, so it starts with the VLC and PI headers but has no terminator. 7.4 s. The key is in `OffAirFixtures.cs`; it was made for this test and is public, so never use it for real traffic. |
| `*.dsdfme.log` | dsd-fme stderr (with ANSI colour codes) from decoding the matching IQ through `Channelizer` with the production `ChannelPipeline.FilterProfile`, dsd-fme build 719d970 (Sep 2026). |
| `*.dsdfme-d6b64f3.log` | The same, from dsd-fme d6b64f3 (Nov 2026, what CI builds). This build doesn't print the DMR voice header, so the first voice burst comes before any talkgroup. The parser must cope with both orders. |

| `dmr_simplex_ts1_cc9_tg763901.p25p2.ambe` | The 216 vocoder frames of the clear DMR call (4.3 s), 9 bytes each, with their error correction, reordered as P25 Phase 2 sends them. |

## Format

- Interleaved unsigned 8-bit I/Q, as written by `rtl_sdr` (centre 127.5).
- **96 000 samples/s.** Tune the channelizer 25 kHz *above* the channel: the channel sits at **−25 kHz** from centre.
- The voice is the test operator counting ("testing one two three…").

## How they were made

1. Captured with `rtl_sdr -f 158.650M -s 960000 -g 15.7 -p 0`, so the channel (158.400 MHz) sat
   at −250 kHz, the same offset FastScan uses for a single-channel bank. The handheld was a few feet from the
   dongle, so the ADC clips heavily during calls (20–50 % of samples). That's left in on purpose,
   because FM survives it and the decoders must too.
2. Each call was cut out, shifted from −250 kHz to −25 kHz, low-pass filtered (Blackman-windowed
   sinc, 38.4 kHz cutoff), decimated by 10 to 96 kS/s and requantized to u8. This keeps the files
   ~1 MB while the fixture still runs through the real channelizer.

The NFM fixture was made the same way from a 90 s capture taken with `rtl_sdr -f 158.150M -s 960000 -g 15.7 -p 0`
(channel at +250 kHz, shifted to −25 kHz). The handheld was again a few feet away: 7 % of ADC samples clip.
The squelch reworked in December 2026 was checked against the whole capture: no false opens on 90 s of
idle noise, a 13 s call held throughout, and the noise reference simulated by
`ChannelPipeline.NoiseReferenceDb` (−8.9 dB) matched the dongle's real idle noise (−8.8 dB).

The encrypted DMR fixture was made the same way as the clear one (channel at −250 kHz, shifted to −25 kHz) and
scaled so the filtered signal doesn't clip again.

The DMR capture is the one that exposed the FastScan scaling bug. Scaled so 1944 Hz hit 80 % of full scale, it
decoded no call LC, no colour code and no audio. Scaled at 5 kHz it decodes completely.

### Synthetic simulcast test

`p25_nac113_tg1.dibits` contains one dibit per byte (0–3), captured with
`dsd-fme -f1 -c call.bin -i - -o - -s 48000` from the filtered FM discriminator
output of the P25 fixture above. It contains the same voice call, including
any original bit errors. `SimulcastFixture` remodulates it with pi/4 DQPSK,
raised cosine shaping, a delayed second path, tuning error and noise. This
exercises the entire decoder but does not represent a local on-air LSM capture.

### P25 Phase 2

There is no Phase 2 system in range, and no Phase 2 voice recording we may distribute. `Phase2Fixture`
builds the calls instead: framing, scrambling, control messages and encryption sync from the standard,
around the real voice in `*.p25p2.ambe`. DMR and Phase 2 use the same vocoder and error correction,
so its frames only had to be reordered. This shows that OpenScanner handles what dsd-fme
decodes. It can't show that dsd-fme and the fixture are right about the standard.

One test uses a real control channel. Its [source](https://sigidwiki.com/wiki/File:P25_Phase_2_TDMA_CC.wav)
states no licence, so it isn't in the repository and Git ignores it. The test passes without checking
anything until you download the file here:

```bash
curl -fLo server/TestData/OffAir/P25_Phase_2_TDMA_CC.wav https://sigidwiki.com/images/d/db/P25_Phase_2_TDMA_CC.wav
```
