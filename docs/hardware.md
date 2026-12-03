# RME Babyface Pro (FS) on Linux: hardware notes

Facts about the device and the kernel driver that bbfmix builds on. Sources:
the kernel driver (`sound/usb/mixer_quirks.c`, the `bbfpro` section), the
controls the running kernel exposes (`amixer -c <card> contents`), and the old
bbfpromix GUI. Where something is not yet confirmed on real hardware, it is
marked **unverified**.

## Device

- USB ID `2a39:3fb0`, shows as "RME Babyface Pro (Class Compliant Mode)".
- ALSA card name contains `Babyface Pro` (for example `Babyface Pro (12345678)`).
  Find the card by name, never by number: the number changes between boots.
- Runs in class-compliant (CC) mode: standard USB audio for streaming, plus
  RME vendor requests for the mixer. There is no other Linux driver.
- Kernel support: `snd-usb-audio` mixer quirk, mainline since 5.10. Tested here
  on 7.3.

## Channel names and order

The kernel uses these two arrays everywhere. Their order is also the order of
the USB streams, so it gives the PipeWire `AUX` port numbers (with the
`pro-audio` profile).

| Index | Input (capture) | Output (playback) | PipeWire capture port | PipeWire playback port |
|------:|-----------------|-------------------|-----------------------|------------------------|
| 0  | AN1 (XLR mic 1)   | AN1 (main out L)  | `capture_AUX0`  | `playback_AUX0`  |
| 1  | AN2 (XLR mic 2)   | AN2 (main out R)  | `capture_AUX1`  | `playback_AUX1`  |
| 2  | IN3 (line in 3)   | PH3 (phones L)    | `capture_AUX2`  | `playback_AUX2`  |
| 3  | IN4 (line in 4)   | PH4 (phones R)    | `capture_AUX3`  | `playback_AUX3`  |
| 4  | AS1 (S/PDIF L)    | AS1 (S/PDIF L)    | `capture_AUX4`  | `playback_AUX4`  |
| 5  | AS2 (S/PDIF R)    | AS2 (S/PDIF R)    | `capture_AUX5`  | `playback_AUX5`  |
| 6–11 | ADAT3–ADAT8     | ADAT3–ADAT8       | `capture_AUX6–11` | `playback_AUX6–11` |

Stereo pairs for outputs: AN1/2, PH3/4, AS1/2, ADAT3/4, ADAT5/6, ADAT7/8.

The playback channel map for the 12-channel stream is
`FL FR FC LFE RL RR FLC FRC RC SL SR TC`. These labels are meaningless; with
PipeWire's `pro-audio` profile the ports are named `AUX0..AUX11` instead.

## The hardware mixer

The device has a routing matrix in hardware. Every output gets its own mix of:
- the 12 hardware **inputs** (zero-latency monitoring), and
- the 12 **playback** channels coming from the computer.

The matrix is the only place that decides what is heard on each output. A
playback channel does not reach any output unless the matrix routes it there.

### ALSA control names (316 controls)

| Control | Name pattern | Count | Type and range |
|---------|--------------|------:|----------------|
| Input → output route | `Mic-<in>-<out> Playback Volume` (inputs AN1/2), `Line-<in>-<out> Playback Volume` (all others) | 144 | integer 0–65536 |
| Playback → output route | `PCM-<play>-<out> Playback Volume` (`<play>` uses output names) | 144 | integer 0–65536 |
| Output level | `Main-Out <out>` | 12 | integer 0–65536 |
| Mic gain | `Mic-AN1 Gain`, `Mic-AN2 Gain` | 2 | integer 0–65 |
| Line gain | `Line-IN3 Gain`, `Line-IN4 Gain` | 2 | integer 0–18 |
| Phantom power | `Mic-AN1 48V`, `Mic-AN2 48V` | 2 | boolean |
| Pad | `Mic-AN1 PAD`, `Mic-AN2 PAD` | 2 | boolean |
| Line sensitivity | `Line-IN3 Sens.`, `Line-IN4 Sens.` | 2 | enum: `-10dBV`, `+4dBu` |
| Clock | `Sample Clock Source` | 1 | enum: `AutoSync`, `Internal` |
| S/PDIF | `IEC958 Switch` (optical out), `IEC958 Pro Mask`, `IEC958 Emphasis` | 3 | boolean |

Plus two read-only PCM channel-map controls, which bbfmix ignores.

Example: `PCM-AN2-PH3 Playback Volume` is "computer playback channel AN2
(`playback_AUX1`) into the left headphone output".

### Value scales

- **Routes and `Main-Out`:** linear gain. `0` = −∞ (off), `32768` = 0 dB
  (unity), `65536` = +6 dB (the maximum). dB = 20·log10(value / 32768).
  The driver has no dB metadata (no TLV), so ALSA tools show raw numbers.
- **Line gain:** 0–18 = 0 to +9 dB in 0.5 dB steps.
- **Mic gain:** 0–65, which matches RME's 0–65 dB range in 1 dB steps.
  **Unverified.** The kernel's encoding looks non-monotonic between 59 and 60;
  check by ear before relying on values ≥ 60.

### Pan

There is no pan control. A mono source on a stereo output is two route
controls, one per side (for example `Line-IN4-PH3` and `Line-IN4-PH4`). Pan is
something bbfmix computes. bbfpromix used a linear balance with no pan law: at
centre both sides were at full level. bbfmix will use a configurable pan law
(see SPEC).

## How the driver keeps state (important)

- **Nothing can be read back from the device.** Every read returns the
  kernel's own cached copy of the last value written.
- **After plug-in, the cache and the device disagree.** The kernel starts every
  control at 0 and sends nothing to the device, while the device keeps whatever
  state it had. Until each control has been written once, what ALSA reports is
  not what you hear. In practice `alsa-restore` writes `/var/lib/alsa/asound.state`
  at boot and on plug-in, which hides this most of the time.
- **Front-panel changes are invisible.** Turning the knob or using the buttons
  on the device changes nothing the kernel can see.
- **Change events work for software writes.** A successful write returns 1, so
  ALSA notifies every subscriber (`snd_ctl_subscribe_events`). Any app that
  listens stays in sync with `amixer`, `alsactl restore` and other tools.
  Writing the same value again sends nothing and causes no event.
- **Resume** re-sends the cached values after suspend.

Consequence for bbfmix: on plug-in and at startup, write the full active preset
to the device so the cache matches reality. Until then, show state as "unknown".

### Kernel quirk: `Main-Out` reads 1 on a fresh device (unverified)

The `Main-Out` controls use mixer indices 992–1003. Index bit 9 overlaps the
value field in the kernel's cache, so a fresh `Main-Out` reads back as `1`
instead of `0`, writing `1` is treated as "no change", and resume may re-send
an even value as value + 1. All `Main-Out` values reading `1` on this machine
match that. To verify in milestone 1: what level does a fresh `Main-Out`
really have, and what changes when it is written?

## Inspecting by hand

Use the card id from `/proc/asound/cards` (here `Pro12345678`) instead of the
card number:

```bash
amixer -c Pro12345678 contents
```

```bash
amixer -c Pro12345678 cget name='PCM-PH3-PH3 Playback Volume'
```

```bash
alsactl monitor
```

Back up and restore the whole mixer state:

```bash
alsactl store -f ~/bbf-backup.state Pro12345678
```

```bash
alsactl restore -f ~/bbf-backup.state Pro12345678
```

(`Pro12345678` is this unit's card id from `/proc/asound/cards`. Other units
have a different serial.)
