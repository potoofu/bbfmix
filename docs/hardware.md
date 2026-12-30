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
  RME vendor requests for the mixer. The other mode, PC mode, needs an
  out-of-tree driver (see "The two USB modes" below).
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

### ALSA control names (314 mixer controls)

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

Plus two read-only PCM channel-map controls (316 in total), which bbfmix
ignores. The full list, as captured from the device, is in
`tests/Bbfmix.Core.Tests/Fixtures/babyface-controls.txt`; a test checks that
bbfmix's generated names match it exactly.

Example: `PCM-AN2-PH3 Playback Volume` is "computer playback channel AN2
(`playback_AUX1`) into the left headphone output".

### Value scales

- **Routes and `Main-Out`:** linear gain. `0` = −∞ (off), `32768` = 0 dB
  (unity), `65536` = +6 dB (the maximum). dB = 20·log10(value / 32768).
  The driver has no dB metadata (no TLV), so ALSA tools show raw numbers.
  Being linear, low levels are coarse: −60 dB is raw 33, one step ≈ 0.26 dB;
  raw 1 is −90.3 dB.
- **Line gain:** 0–18 = 0 to +9 dB in 0.5 dB steps.
- **Mic gain:** 0–65 = 0 to +65 dB in 1 dB steps. Verified 2026-12-05 by
  measuring the noise of the unconnected Mic 2 input while stepping its gain:
  the noise rises 1 dB per step from about 36 up to 65, with no jump at 60 or
  at 64–65 (where the kernel's encoding changes). Below about 30 the converter's
  own noise hides the preamp, so low steps couldn't be measured this way.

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
  on the device changes nothing the kernel can see. This includes the input
  gains: on this machine every gain reads 0 in the kernel, but the mic in use
  clearly has gain (normal speech shows about half scale). `alsa-restore` saves
  and writes 0, which counts as "no change", so the front-panel gain survives.
- **Change events work for software writes** (verified 2026-12-05). A
  successful write returns 1, so ALSA notifies every subscriber
  (`snd_ctl_subscribe_events`). `bbfmix monitor` saw writes from `amixer` and
  from bbfmix itself. Writing the same value again sends nothing to the device
  and causes no event.
- **Resume** re-sends the cached values after suspend.

Consequence for bbfmix: on plug-in and at startup, write the full active preset
to the device so the cache matches reality. Until then, show state as "unknown".

### Kernel bug: an odd value breaks a route's address (important)

Every volume control (routes and `Main-Out`) keeps two things in one number in
the kernel: the device address in bits 0–9, and the value from bit 9 up. Bit 9
is shared. Verified in `sound/usb/mixer_quirks.c` (`snd_bbfpro_vol_put`) and on
the device (2026-12-05):

- `vol_put` takes the address as `private_value & 0x3ff` and stores
  `address | (value << 9)`. An **odd** value sets bit 9, and from then on it is
  part of the address.
- That first odd write still reaches the right place. **Every later write of
  that route goes to address + 512** in the device: not to the route. Nobody
  knows what lives there. Reads return `value | 1` from then on.
- It lasts until the controls are created again: replug the Babyface or reboot.
- Who writes odd values: bbfpromix (it wrote raw 1 for "off" and 32769 for
  0 dB), `amixer`, and `alsa-restore`, which writes whatever odd values
  `/var/lib/alsa/asound.state` holds on every boot and plug-in. On this machine
  that file had 56 odd route values, so most routes were broken from boot.
- bbfmix's first `--resync` (2026-12-05 12:32) wrote 1 then 0 to the clean
  routes, breaking all 288. Its later writes went to unknown addresses. What you
  hear didn't change, because every intended value was already in place.

How bbfmix deals with it:
- It only ever writes even values to volume controls (`Levels.Even`; the
  difference is 1/65536) and nudges by 2 in `--resync`.
- It reads volumes with bit 0 cleared.
- A route that reads odd is **broken**: `set` refuses it, `preset apply` skips
  it and lists it, and `dump` warns. The fix is a replug.
- To stop `alsa-restore` breaking routes again after a replug, the Babyface's
  route values in `asound.state` must be even. Once a session has only even
  values, `alsactl store` at shutdown saves even values, and the cycle stays
  clean. Don't use bbfpromix again.
- Done on this machine (2026-12-05): the user installed an `asound.state` with
  the 42 odd Babyface route values made even (`Main-Out` untouched) and
  replugged. After plug-in all 288 routes read even (none broken), and
  `preset apply desktop --resync` wrote 288 controls with no route skipped and
  no route odd afterwards. Verified on hardware.

The real fix is in the kernel: keep the address out of the value's bits (for
example `SND_BBFPRO_MIXER_VAL_SHIFT` 10). Not reported upstream yet.

### Kernel quirk: `Main-Out` always reads back with bit 0 set

The same bug from the other side: `Main-Out` addresses are 992–1003, which have
bit 9 set already. Writes always reach the right place, but reads return
`value | 1`. Verified on
the device (2026-12-05, on the unused `Main-Out ADAT3`):

| Write | Reads back | Event / sent to device |
|------:|-----------:|------------------------|
| (fresh) | 1 | – |
| 1 | 1 | no: equals the cached 1 |
| 0 | 1 | yes |
| 16384 | 16385 | yes |
| 16385 | 16385 | no: equals the cached 16385 |

The value sent to the device is the one written, not the cached one, so writes
of even values reach the device correctly. Resume re-sends `value | 1`, which is
inaudibly different.

How bbfmix deals with it: it only writes even values to `Main-Out` and clears
bit 0 when reading. A `Main-Out` that reads exactly 1 is shown as "unknown".

**What a fresh `Main-Out` means in practice:** on this machine every `Main-Out`
reads 1, and `/var/lib/alsa/asound.state` stores 1, so `alsa-restore` never
sends anything (writing 1 is "no change"). The device therefore runs on its own
output levels, and the phones are clearly not at −90 dB.

**`Main-Out` and the front-panel knob are the same setting; the last change
wins** (listening test on the phones, 2026-12-05):
1. Writing `Main-Out PH3` = −20 dB made the left phones side clearly quieter.
2. Turning the phones knob afterwards changed both sides and set the left side
   back to the same level as the right: the knob overwrote the −20 dB.

Consequences:
- After any knob turn, the kernel's `Main-Out` value is stale, and nothing can
  tell (front-panel changes are invisible).
- **Danger at boot:** whatever `Main-Out` value is cached at shutdown is saved
  to `asound.state`, and `alsa-restore` sends it on the next boot or plug-in,
  overriding the knob. A loud value saved there would be loud at the next boot.
- bbfmix therefore leaves output levels to the knob by default: presets don't
  include `Main-Out`, and the hotplug apply never writes it. `bbfmix set
  <out> level` stays available for outputs without a knob (S/PDIF, ADAT) and
  for anyone who wants it.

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

## PipeWire findings

Seen on the development machine (PipeWire with WirePlumber, systemd user
services), 2026-12-05.

- `pw-link` links die with the node: a replug creates a new Babyface node, so
  links made by a script at login are gone until the script runs again. A
  loopback with `target.object` is relinked by WirePlumber on its own;
  confirmed with a replug.
- Loopbacks with `node.dont-fallback = true` were gone after two replugs, while
  one without it survived. Cause, from WirePlumber 0.5's
  `linking/find-defined-target.lua`: a stream with `dont-fallback` whose
  target is missing is destroyed unless it also has `node.linger = true`;
  with linger it waits. Checked 2026-12-07 with `pw-loopback` (WirePlumber
  0.5.19, PipeWire 1.6.12) on nodes that target a missing node: without
  linger they were gone at once, with linger they stayed unlinked, and one
  linked as soon as a node of its target's name appeared. **Not yet tried
  with a replug** of the Babyface. bbfmix's file uses both on the streams to
  and from the Babyface, so they never fall back to the default devices.
- A mono feed (`[ MONO ]`) into a stereo loopback is linked to both FL and FR,
  so the upmix works at the graph level.
- WirePlumber's saved default (`~/.local/state/wireplumber/default-nodes`)
  beats `priority.session`. When the saved node is gone (for example after
  renaming it), WirePlumber takes the first available entry of its default
  history (`default.configured.audio.sink.N`), not the node with the highest
  `priority.session`, so apps can end up on another card.
- The configured defaults live in PipeWire's "default" metadata
  (`default.configured.audio.sink` = `{"name": …}`), which `pw-metadata -n
  default` lists; `wpctl set-default` and `pactl set-default-sink` write the
  same key. bbfmix writes it with `pw-metadata`; `bbfmix pw restart` restarted
  PipeWire, found both nodes and set both defaults within 0.7 s.
  **Unverified**: that WirePlumber saves a value written this way to
  `default-nodes` (it does for wpctl and pactl).
- `wireplumber.service` and `pipewire-pulse.service` have
  `BindsTo=pipewire.service`. The pulse server runs as its own process, so it
  doesn't show up in `pw-dump`; its socket is `$XDG_RUNTIME_DIR/pulse/native`.

## The two USB modes

From RME's manual (User's Guide Babyface Pro FS, chapters 30 to 34) unless
marked otherwise.

- **CC mode** (`2a39:3fb0`), class-compliant: "full 12 input and 12 output
  channels at up to 192 kHz" (ch. 32.2). Confirmed here on 2026-12-06 in
  `/proc/asound/card*/stream0`: 12 in and 12 out, S24_3LE, 44.1/48/88.2/96/
  176.4/192 kHz, 125 µs packets; the 2-channel altsets are there too.
  `snd-usb-audio` runs with `lowlatency=Y`.
- **PC mode** (`2a39:3fc0`), the mode of RME's Windows and macOS driver.
  The stock kernel can't drive it: the audio runs on interrupt endpoints.
- **Switching** (ch. 34): hold SELECT and DIM while plugging in USB; the
  meters show CC for about 2 s. The same again switches back (shows PC).
  Without a USB data connection it can be switched any time by holding both
  for 2 s. CC is shown on every power-on. **Unverified** here.
- RME on CC mode with a computer (ch. 30): no TotalMix and no effects. The
  iPad app TotalMix FX for iPad controls the unit "fully" in CC mode, so
  more of the DSP may be reachable in CC mode than Linux exposes.
  **Unverified**.
- The DSP (product page and ch. 21): 3-band parametric EQ and low cut on
  every input and output. Reverb and echo are computed on the host (RME:
  not available standalone or on iPad), with the FX bus on channels 13/14.
- Converter delay (ch. 28.2): AD 5 samples, DA 7 samples (0.10 + 0.15 ms
  at 48 kHz), the same in both modes.

PC mode on Linux: the driver `snd-usb-babyface-pro`
(https://github.com/ismail-bahloul/babyface-pro-linux, GPL-2.0-only, 0.2.8
on 2026-12-05). From its own documentation, **not tried here**:
- 2 to 14 channels at 32 to 192 kHz, with 13/14 the FX bus.
- The DSP as ALSA controls: masters, the 6x14 crosspoints, preamps, 48V,
  PAD, EQ and low cut, width, M/S, phase, trim, loopback, varispeed, DIM,
  mono, Main pair, meters, and the front panel as read-only controls.
- Its mixer state survives re-probe and suspend (the firmware has no mixer
  readback; the driver keeps a copy).
- Round trip through PipeWire: 4 periods + 42 frames (170 frames at a
  quantum of 32, 938 at 256), digital loopback, no converters. It publishes
  no figure for CC mode, and none has been measured here.
- Mainline status: v8 posted to linux-sound on 2026-11-04, a v9 being
  prepared. Not in sound.git (for-next, for-linus), linux-next or mainline
  as of 2026-12-06.
- TuxMix's notes describe the same CC-mode kernel bug as above (odd values
  move a route's address), found independently.

### PC mode on this unit (2026-12-07)

Seen on the device with the driver 0.2.8 (AUR `snd-usb-babyface-pro-dkms`,
built by DKMS for linux-cachyos 7.3 and the LTS kernel, Secure Boot off).
Only read: nothing was written to the unit in PC mode.

- **Switching** works as RME describes: SELECT + DIM while plugging in USB,
  both ways. The unit came up as `2a39:3fc0`, and back as `2a39:3fb0`.
  Back in CC mode the hotplug service applied the active preset and the
  PipeWire devices relinked, as after any replug. The CC card's number
  changed (0 to 1): find it by id, not by number.
- **The card:** id `BabyfacePro`, name "Babyface Pro", long name "RME
  Babyface Pro (proprietary mode)". Unlike CC mode the name has no serial.
  bbfmix's udev rule only matches `3fb0`, so nothing ran in PC mode.
- **240 controls** (the driver's docs say 124: out of date). The full list,
  with ranges, choice lists, dB scales and the values on load, is
  `src/Bbfmix.Core/Devices/Pro/pc-mode-controls.txt` (now that of 0.2.13,
  see "Driver 0.2.13" below).
- **Names are not unique: a control is its name and index.** The matrix and
  the output masters are all "… Playback Volume", and per-source controls
  keep the source's number as index (`AN2 Phase Switch` is index 1).
  bbfmix's backend identifies controls by name and index (`ControlId`).
- **Sources:** AN1 to AN4 (mono), then the pairs AS1/2, ADAT3/4, ADAT5/6,
  ADAT7/8 and PB1 to PB6 (playback channels 1/2 … 11/12). Playback comes in
  pairs, so a CC route of one playback channel (such as "PCM AN2 → PH3")
  has no exact counterpart.
- **Matrix:** 84 controls, `<source> Playback Volume` with index = output
  pair × 14 + source, output pairs AN1/2, PH3/4, AS1/2, ADAT3/4, ADAT5/6,
  ADAT7/8. 2 values (left, right), integer, TLV linear from mute to +6 dB
  at the top: 11585 for the mono sources AN1 to AN4, 16384 for the pairs.
  0 dB is 8192 on the stereo scale (the driver equates 0x16a0 mono with
  0x2000 stereo).
- **Output masters:** `<pair> Playback Volume` with index = the pair, 2
  values, 0 to 193 in 0.5 dB steps from −90.5 dB (0 = mute, 181 = 0 dB,
  193 = +6 dB), plus `<pair> Playback Switch`.
- **Inputs:** `Mic 1 Capture Volume` index 0 to 3 (0 to 65 dB for the mics,
  0 to 9 for index 2 and 3), `Phantom Power Mic 1` and `Pad Mic 1` index 0
  and 1, `Instrument Ref Level` (2 values: +4dBu, −10dBV, Boost). Per
  analog input: `Trim Volume` (−65 to +6 dB), `Phase Switch`, and the EQ:
  `EQ Enable`, three bands of `Type` (Off, Bell, Low Shelf, High Shelf),
  `Freq` (0 to 20000), `Gain` (−240 to 240, so 0.1 dB steps) and `Q` (5 to
  1000), and `Low Cut Freq` / `Low Cut Slope` (6 to 24 dB/oct). The EQ is
  on the four analog inputs only, not on the outputs.
- **Per source:** `FX Send` (0 to 4096); per stereo source `Width` (−100 to
  100); per playback pair `Stereo Split Switch`; per output pair `FX Return`
  (0 to 16384) and `Loopback Switch`.
- **Global:** `Sample Clock Source` (Internal, Optical In), `Optical Out
  Format` (ADAT, S/PDIF), `Varispeed Pitch` (−50 to 50), `Dim Switch`,
  `Dim Level` (0 to 65, 20), `Main Mono Switch`, `Main Out` (which pair,
  PH3/4 by default), `Cue` (Off or a pair), `Host FX Switch`, `EQ for Record
  Switch`, `Meter Post FX Switch`, `FX Send Volume`, `AN 1>2 Switch`,
  `AN1/2 Link Switch`, `MS Processor Switch`.
- **No meter controls**, although the driver's documentation lists meters.
- **Units:** EQ gain −240 to 240 is tenths of a dB (±24 dB), Q 5 to 1000
  hundredths (0.05 to 10, 100 = 1.0 on load), EQ and low-cut frequencies Hz;
  measured, see below. **Unverified:** `Dim Level` 0 to 65 as dB of
  attenuation (DIM audibly works); `Width` as percent (100 = full stereo).
- **Front panel, read-only:** `Front Panel Button` (0 to 6), `Wheel`, `In`,
  `Out`, `Mix`, `Dim`, `DIM Button Press Count`; `Front Panel Selection`
  (3, read-write) tells the driver what the LEDs show.
- **On load the driver set:** AN1/2 and PH3/4 masters at −20 dB (141), the
  digital ones at 0 dB, every playback pair (PB1 to PB6) into every output
  pair at 0 dB (8192, 8192; read back from the driver, not checked by ear),
  48V on Mic 1 (as it was), Main Out PH3/4. So switching to PC mode changes what the user hears.
- **PipeWire:** the card came up with the "stereo-fallback" profile;
  "Pro Audio" gives 14 channels each way (AUX0 to AUX13). Channels 1 to 12
  are in CC mode's order (in: AN1, AN2, IN3, IN4, AS1, AS2, ADAT3 to 8; out:
  AN1, AN2, PH3, PH4, AS1, AS2, ADAT3 to 8), 13/14 the FX bus. Node names
  are those of CC mode with `-05` instead of `-00`
  (`alsa_output.usb-RME_Babyface_Pro__<serial>__<usb serial>-05.pro-output-0`).
  Checked by ear (2026-12-07, beeps on one channel at a time, every
  playback pair at 0 dB into the phones): playback AUX0 and AUX2 are left,
  AUX1 and AUX3 right, so a playback pair's left goes to an output pair's
  left. Capture AUX0 is AN1 (Mic 1): the EQ measurements below were
  recorded from it.

### First session with bbfmix in PC mode (2026-12-07)

- bbfmix found the card, told the mode from its controls, and read all
  101 controls it uses. `bbfmix mode` saw `3fc0` with the driver bound.
- Writes on ADAT 7/8 (nothing connected) read back from the driver as
  calculated: Line 4 at −12 dB pan L30 = 1240, 760 (mono scale, 0 dB =
  0x16a0); −20 dB on one side of a playback pair = 819; master −6 dB =
  169. Writing the same values back gave a state file identical to the
  backup. Not heard, as nothing was connected there.
- **A class-compliant preset must not be applied in PC mode as it is.**
  A typical CC preset routes single playback channels (PCM AN2 left, PCM
  PH4 right); PC mode only has playback pairs, so they drop out and the
  preset would mute everything. Its clock "AutoSync" maps to "Optical In",
  which is wrong without an optical signal.
- **The PipeWire file targets the CC nodes (`-00`).** In PC mode those
  don't exist, and loopbacks without `node.dont-fallback` linked to the
  default devices instead: the IN3/IN4 loopbacks took the Virtual
  Microphone as input, so Mic 1 was heard on the right side of the phones
  through the desktop sink. Nothing in the hardware matrix routed it. Fixed in the generator: the streams wait for their node
  (`node.dont-fallback` + `node.linger`), and bbfmix shows when the file
  targets the other mode's nodes.
- bbfmix's udev rule only matches `3fb0`, so nothing was applied in PC
  mode. Switching back to CC mode, the hotplug service applied the preset
  and PipeWire relinked to the `-00` nodes, as after any replug.
- A running TUI waited forever after the switch, because it refused a card
  in the other mode. It now starts again with a device for the new mode.

### Hardware session with the PC-mode package (2026-12-07)

- **Hotplug across a mode switch works.** After switching to PC mode with
  the new udev rule (3fc0) and service installed, the service ran:
  `preset apply --active` found no PC preset (`active_preset_pc` unset) and
  did nothing; `pw follow` rewrote the generated file from the `-00` to the
  `-05` nodes, restarted PipeWire and set the defaults. All Babyface streams
  linked to the `-05` nodes.
- **A desktop sink on PCM AN2 + PCM PH4 (one channel of two pairs) can't be
  stereo in PC mode**: the driver's mix plays both on the right (AUX1 and
  AUX3 are the right sides of their pairs). Sinks that should work in both
  modes use one playback pair, such as PCM PH3/PH4.
- **EQ, measured** (Mic 1's own noise recorded from capture AUX0 with the EQ
  on, "EQ for Record" on, compared with the EQ off; median spectra, room
  noise varies by about ±1 dB): a Bell at 1000 Hz, Q 1.00, set to +3, +6,
  +12, +18, +24 and −12 dB measured +2.3, +6.0, +12.8, +18.3, +23.1 and
  −11.9 dB at 1 kHz, about a third of that an octave away. The peak moved
  with the frequency (150 Hz, 5000 Hz), and Q 5.00 gave a narrow peak. So
  gain is tenths of a dB, frequency Hz, Q hundredths.
- **Low cut**: 300 Hz at 6 dB/oct gave −10 dB at 100 Hz and −15 dB at 50 Hz,
  a first-order high-pass at 300 Hz, so the value is Hz. It works only
  while `EQ Enable` is on; 0 Hz is off. A band set to frequency 0 was not
  tried.
- **DIM**: audibly quieter by ear; the amount (20 on load) not measured.
- **Replug in PC mode**: the unit first enumerates for about 0.3 s as
  `3fb0` (class-compliant, no card), then about 5 s later as `3fc0`, and
  the driver binds at once. The `3fb0` add started the service; the `3fc0` card arrived
  while it was still running, so systemd merged that start and nothing
  applied the preset. Here the unit then reset by itself (stream errors
  −71, disconnect, re-enumeration about 10 s after the plug-in), which
  started the service again and applied the PC-mode preset. Since then the
  service's preset step waits up to 10 s for a Babyface card. Whether the
  extra reset happens on every replug is unknown.
- **Suspend (S3)**: on resume the USB bus was reset ("reset high-speed USB
  device"), no new device, so no udev add and the service didn't run. The
  driver kept the mix (it still matched the applied preset), and audio
  came back in stereo.
- **Second replug in PC mode** (with the card wait installed): the unit came
  up straight as `3fc0`, with no class-compliant flash and no extra reset;
  the service applied the PC-mode preset within 2 s. So the flash doesn't happen
  on every replug, and the wait wasn't needed this time.
- **Switch back to class-compliant mode**: the service applied the
  class-compliant preset, `pw follow` moved the file back to the `-00`
  nodes and restarted PipeWire, and a sink on PCM PH3/PH4 played in stereo
  on the phones.

### Driver 0.2.13 (2026-12-24)

Compared with 0.2.8 by reading the controls of the running driver, plus its
changelog. Only read: nothing was written to the unit.

- **437 controls.** Of 0.2.8's 240, 239 have the same name, index, type,
  count, range and choices. One is gone: `MS Processor Switch`. bbfmix 0.2.1
  needs it, so with 0.2.13 every preset apply (also on plug-in), `preset diff`
  and the mixer fail with `Unknown control "MS Processor Switch"`.
- **M/S** is now one switch per pair (`AN1/2 MS Processor Switch`, `AN3/4 …`,
  each stereo source) and decodes the pair as mid and side. According to the
  changelog the old global switch only muted AN2 in two mixes. bbfmix's `ms`
  setting uses the AN1/2 one, and does not exist on older drivers.
- **Settings the driver has no control for** are left out by bbfmix since
  then (with a warning in the log if the preset lists one), instead of failing
  the whole preset.
- **New, not used by bbfmix:** EQ and low cut on the digital inputs
  (`AS1/2 EQ …`) and on all outputs (`PH3/4 Output EQ …`), with a left and a
  right value; `Phase Switch` and `Trim Volume` on every source;
  `Output Phase Switch` and `Output No Trim Switch`; `AN1/2 Width`,
  `AN3/4 Width`; `FX Send Stereo Switch` for the two analog pairs. bbfmix's
  presets neither save nor reset these.
- **From the changelog, not checked here (unverified):** the unit runs at most
  21 mono EQs up to 48 kHz, 10 up to 96 kHz and 5 above, and switching on one
  more fails with "no space left on device". `Phase Switch` on AN1 to AN4 now
  inverts both sides of the mixes (before, only the left). The low cut now
  follows the sample rate (it was 2 to 4 times too high above 48 kHz).

### Driver 0.2.14 and its WirePlumber rule (2026-12-24)

Read from its source and changelog; installed here since, and the points marked
as confirmed were read on the unit on 2026-12-25. The kernel module is that of 0.2.13. The AUR package adds
`/usr/share/wireplumber/wireplumber.conf.d/51-rme-babyface-pro.conf`, which
applies to PC mode only (it matches `alsa.driver_name`):

- **Port names:** on the Pro Audio profile `playback_AUX2` becomes
  `playback_PH3`, `capture_AUX2` becomes `capture_AN3` (bbfmix's IN3), and
  channels 13/14 are `FX_L` and `FX_R`. Only the port name changes:
  `audio.position` and each port's `audio.channel` stay AUX0 to AUX13. Class-compliant
  mode keeps the AUX names.
- **bbfmix's generated file still links correctly.** It selects channels by
  `audio.position`. Checked with a separate PipeWire 1.6.12 and WirePlumber
  0.5.21 without hardware: null sinks with the Babyface's node names and the
  rule's `node.channel-names`; `bbfmix.output.out:output_AUX2` was linked to
  `playback_PH3`, and the inputs likewise. Confirmed on the unit: the same
  links there, and AN1, AN3 and AN4 into bbfmix's inputs.
- Connections made by port name (`pw-link` scripts, saved patchbay or DAW
  sessions) must be made again.
- **Latency:** `node.latency = 256/48000`, a request: the graph runs at 256
  frames (5.3 ms) while the Babyface is in use, not at PipeWire's default of
  1024 (21 ms), unless an application asks for less. Confirmed: `pw-top` shows
  256 at 48 kHz on both nodes, with an application asking for 512 connected.
- The sample rates are limited to the nine the driver has, and both nodes are
  described as "Babyface Pro FS". bbfmix finds them by `node.name`, which
  stays the same.
- It doesn't choose the Pro Audio profile; that still has to be set.

### Driver 0.2.15 (2026-12-25)

Read from its source (diff to 0.2.14) and changelog. The behaviour below is
**unverified** on the unit, except where noted.

- **No control was added, removed or changed** (437), and the WirePlumber rule
  is the same. bbfmix needs no change.
- **ADAT output levels** no longer also write the front panel's gain registers
  (0x000A to 0x000D). According to the driver's author, those writes changed no
  input gain.
- **Front panel gain wheel:** while `Front Panel Selection` is Unknown for the
  IN pair shown (index 0 = AN1/2, 1 = IN3/4), as after every plug-in or driver
  load, turning it no longer changes the gain: the driver puts both gains of the
  pair back to its control values. Before, the unit changed the gain and the
  control kept the old value, so bbfmix showed a wrong one. To use the wheel,
  set `Front Panel Selection` to what the LEDs show; the gain control then
  follows. bbfmix sets it as `an12-wheel` and `in34-wheel` (DSP screen, `bbfmix
  set`), never from a preset. Confirmed on the unit (2026-12-30, driver
  0.2.17): with AN1/2 set to Left, as its LED showed, 12 wheel counts took
  `Mic 1 Capture Volume` from 0 to 12 and left the other gains alone; the OUT
  wheel's phones level also showed in its control. Another SELECT
  press moved the control to Right by itself. SET (the A button) then
  switched AN2's 48V on, and its control followed. With AN1/2's
  selection known, the unit's SET button also switches those mics' 48V. bbfmix
  can't prompt when the wheel is turned: `Front Panel Wheel` also counts in OUT
  mode, and no control says which mode the panel is in.

### Drivers 0.2.16 to 0.2.18, and meters to come (2026-12-30)

Read from the source (diff to 0.2.15) and changelog. 0.2.17 runs here; 0.2.18
is in the AUR but not installed here. Only read: nothing was written to the
unit. Except for the first point, all of this is **unverified** on the unit.

- **No control was added, removed or changed.** Checked on the unit with
  0.2.17: the same 437 controls as `pc-mode-controls.txt`, with the same types,
  value counts, ranges and choices. In 0.2.18 only the DIM code changed. The
  WirePlumber rule is the same. bbfmix needs no change.
- **0.2.16, input gains:** loading the module sets the four gains to what the
  controls show. Before, the unit could keep an old gain with its control at 0.
- **0.2.16, failed writes:** the driver writes the control's old value back, so
  the unit no longer stays half way.
- **0.2.17, latency:** the round trip through PipeWire at 48 kHz (the driver's
  figures, digital loopback) falls from 938 to 522 frames at a quantum of 256,
  490 to 266 at 128, 298 to 154 at 64 and 202 to 90 at 32. The figures for
  0.2.8 further up no longer hold.
- **0.2.18:** the unit's DIM LEDs also light when Main Out is not PH3/4.
- **Level meters** are merged for 0.2.19 (not released yet): `Level Meter Peak`
  and `Level Meter RMS`, read-only, 40 values each, linear from 0 to 0x7fffff
  (0 dBFS). Values 0-11 are the inputs, 12-23 the playback channels, 24-25 the
  FX return, 26-37 the outputs after their faders, 38-39 the FX send. They are
  volatile, so they must be polled; the driver holds a peak for at least 50 ms.
  They are on the **PCM** interface, and `AlsaMixerBackend` only takes MIXER
  controls: bbfmix ignores them until it gets support for them.
