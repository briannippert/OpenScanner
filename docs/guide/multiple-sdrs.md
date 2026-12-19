# Multiple SDRs

One RTL-SDR can listen to multiple channels at once within a capture window of about 2.4 MHz. OpenScanner calls this **fast-scanning**. A dongle that **hops** retunes between frequencies and can miss a call while listening elsewhere. Adding dongles lets you cover more windows at once.

## Adding a dongle

Plug it in. OpenScanner checks for dongles every 15 seconds, or straight away when you press **Rescan** in [Settings → Radios](settings.md#radios). New dongles appear there as **SDR 2**, **SDR 3** and so on, and are put to work immediately.

Prefer a powered USB hub or separate ports: each dongle draws power and streams several MB/s.

### Give each dongle its own serial number

Most dongles leave the factory with the serial `00000001`. If two share a serial, OpenScanner can only tell them apart by USB port order, and their settings (name, gain, ppm) can swap if they are replugged in a different order. Settings shows a warning when this happens.

Set a unique serial on each, one at a time, with OpenScanner stopped:

```bash
sudo systemctl stop openscanner
rtl_eeprom -d 0 -s ROOF0001   # -d is the index rtl_test lists the dongle at
# unplug and replug the dongle, then repeat for the next one
sudo systemctl start openscanner
```

Serials made only of digits are fine; OpenScanner never passes a serial to the tools, only the dongle's current index.

## Auto and Manual assignment

Choose the mode under **Channel assignment** in [Settings → Radios](settings.md#radios).

### Auto

OpenScanner remembers which uniquely identified receiver carried each FastScan
frequency across restarts and USB changes. It favors the previous receiver
when placing each window, after deciding which channels fit. This history
starts with the first plan saved by this version. Use Manual for a fixed
assignment.

OpenScanner tries to fast-scan every channel. If the channels span too many windows, it normally reserves one dongle to hop through the remaining frequencies.

Turn on **High priority (prefer continuous wideband scanning)** in [Manage Channels](channels.md) for channels you want to hear continuously. [Trunked P25 systems](channels.md#trunked-p25-systems) always count as high priority. Auto mode favors windows covering the most priority channels, then the most channels overall. When coverage is equal, it prefers separate analog and digital windows so each can use its own [gain](#gain).

!!! warning "High priority can leave channels unscanned"
    If using the last dongle for a fixed window covers more priority channels, OpenScanner uses it for that window. No dongle remains to hop through frequencies outside the selected windows.

    For example, with one dongle and channels at 154 and 460 MHz, marking 460 MHz high priority keeps the dongle on 460 MHz. To scan both, clear the priority flag to resume hopping or add another dongle.

### Manual

You pick the SDR for each channel in [Manage Channels](channels.md#sdr): the **SDR** dropdown next to each channel. Each dongle fast-scans its channels if they fit in one window and hops through them if they don't.

Channels left on **Auto**, and channels pinned to a dongle that is unplugged or disabled, are still scanned. OpenScanner places them, in this order:

1. beside pinned channels of the same kind (analog or digital) that they fit next to;
2. on dongles with nothing pinned to them, planned as in Auto mode;
3. beside any pinned channels they fit next to, rather than hopping;
4. on a dongle that hops anyway.

These show **AUTO → SDR name** in Manage Channels. A channel is only left out when placing it would mean overriding one of your pins; it shows **NOT SCANNED** and Settings warns about it.

Pins are kept when you switch to Auto, ready for switching back.

## Gain

Each dongle's card shows the gain it uses now. Choose **Automatic** for the tuner's own gain control, or **Manual** for a fixed value in dB.

Which gain that is depends on the channels the dongle carries, since analog and digital suit different values. OpenScanner keeps three for each dongle and switches between them when the channels change. The ones not in use are under **Advanced**:

| Gain | Used when the dongle carries |
|---|---|
| **Analog** | only analog channels (NFM, AM) |
| **Digital** | only digital channels (P25, DMR) |
| **Mixed** | both |

Digital decoding usually wants less gain than analog listening. P25 and DMR are decoded symbol by symbol, and front-end overload or intermodulation from a strong nearby signal breaks decoding well before it would be audible on an analog channel. Analog benefits from extra gain on weak signals.

A good starting point is to leave the gain on **Automatic**, then:

- if the card shows [**Overloaded: lower the gain**](settings.md#radios), or digital audio is choppy while the signal is strong, switch to **Manual** and lower it;
- if weak analog channels are missed, switch to **Manual** and raise it.

Automatic gain can stay too high when a strong transmitter is nearby. A lower manual gain fixes that.

A hopping dongle listens to one channel at a time, so it uses each channel's own gain (analog or digital) as it goes. Its card shows both when it carries both.

## Frequency correction

Every dongle's crystal is off by a different amount, so each has its own **PPM**. See [Frequency correction](settings.md#frequency-correction) for how to check and apply a stable estimate.

## Turning a dongle off

Switch a dongle off in Settings to stop using it without unplugging it, for example to keep it for other software. Its channels move to the remaining dongles.

## Diagnostics

[RF Spectrum Debug](../troubleshooting.md#rf-spectrum-debug) has an **SDR** picker when more than one dongle is attached. Only the chosen dongle stops scanning while the sweep runs.
