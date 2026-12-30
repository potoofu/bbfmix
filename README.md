# bbfmix

[![CI](https://github.com/potoofu/bbfmix/actions/workflows/ci.yml/badge.svg)](https://github.com/potoofu/bbfmix/actions/workflows/ci.yml)

A terminal mixer and routing tool for the RME Babyface Pro (FS) on Linux.

The Babyface's hardware mixer shows up on Linux as ALSA controls: from the
kernel in class-compliant mode, or from an extra driver in RME's PC mode (see
[USB modes](#usb-modes)). bbfmix gives that mixer a usable interface, like a
small TotalMix in the terminal:

- **Mixer:** routes, levels, pan, mute and solo per output pair; input gain,
  48V, PAD and line sensitivity. Keyboard and mouse.
- **PC mode:** EQ and low cut of the four analog inputs, trim, phase, width
  of the stereo sources, DIM, mono, Main Out, cue and loopback, on a DSP
  screen and with `bbfmix set`. The driver has no meters.
- **Presets:** save the whole mixer, apply it again, see what differs.
- **Hotplug:** the active preset is applied when the Babyface is plugged in and
  at login, because the device forgets the mixer when it loses power. Each USB
  mode has its own active preset, and when the unit comes back in the other
  mode, the PipeWire file is moved to its nodes (`bbfmix pw follow`).
- **PipeWire:** virtual outputs and inputs on the Babyface's channels (for
  example "Desktop" on the headphones, or a "Microphone" made of Mic 1 and
  Line 4). bbfmix writes the PipeWire config, restarts PipeWire and sets the
  default devices.

It replaces bbfpromix plus hand-written PipeWire loopback files and `pw-link`
scripts.

## Requirements

- Linux with kernel 5.10 or newer (the `snd-usb-audio` Babyface mixer support).
- An RME Babyface Pro or Babyface Pro FS, in class-compliant mode (nothing
  else needed) or in PC mode (needs the `snd-usb-babyface-pro` driver).
- For the PipeWire part: PipeWire with WirePlumber, and the Babyface in the
  **Pro Audio** profile (pick it in pavucontrol). `bbfmix pw status` checks it.
- For hotplug: systemd (user services and udev).

## Install

### Arch Linux

bbfmix is not in the AUR yet. Until it is, build the package from the
`PKGBUILD` in [packaging/aur](packaging/aur). It downloads the tagged release
from GitHub, builds and tests it, and needs the `dotnet-sdk` package to build:

```bash
git clone https://github.com/potoofu/bbfmix.git
```

```bash
cd bbfmix/packaging/aur && makepkg -si
```

The package installs the udev rule, so no extra root step is needed for
hotplug. Update by pulling and running `makepkg -si` again.

### Release binaries

Each [GitHub release](https://github.com/potoofu/bbfmix/releases) has
self-contained binaries for `linux-x64` and `linux-arm64` and their
`sha256sums.txt`. They need only `alsa-lib`:

```bash
sha256sum --check --ignore-missing sha256sums.txt
```

```bash
install -Dm755 bbfmix-*-linux-x64 ~/.local/bin/bbfmix
```

### From source

Needs the .NET 10 SDK. This builds one self-contained file (no .NET needed to
run it, only `alsa-lib`):

```bash
dotnet publish src/Bbfmix -c Release -r linux-x64 -o out
```

```bash
install -Dm755 out/bbfmix ~/.local/bin/bbfmix
```

Use `-r linux-arm64` on ARM.

## First run

1. Run `bbfmix`. It opens the mixer on the Babyface it finds.
2. Set it up: pick a mix with `Tab` or `1`–`6`, add sources with `+`, change
   levels with `←` `→` and pan with `,` `.`. `?` shows every key.
3. Save it: `p`, then `n`, and give the preset a name. It becomes the active
   preset.
4. Hotplug: run `bbfmix install-hotplug` (or press `i` on the Setup screen,
   `S`). Without the Arch package it then shows two `sudo` lines that install
   the udev rule; bbfmix never runs `sudo` itself.
5. Optional, virtual devices: on the Routing screen (`R`), add an output with
   `n` or an input with `N`, pick its channels, write with `w` and let bbfmix
   restart PipeWire.

The screens: `M` mixer, `R` routing, `S` setup, and `D` DSP in PC mode.

## A starting setup

The Babyface's channels have short names, and every output name appears
twice. This section explains them and sets up a common layout: computer
sound on the speakers and the headphones, and Mic 1 as the microphone.

### The names

| Name | Label in bbfmix | What it is | PipeWire channel |
|---|---|---|---|
| **Inputs** | | | |
| AN1, AN2 | Mic 1, Mic 2 | the two XLR mic inputs (with 48V and PAD) | AUX0, AUX1 |
| IN3, IN4 | Line 3, Line 4 | the two jack inputs (line or instrument) | AUX2, AUX3 |
| AS1, AS2 | S/PDIF L, R | optical input in S/PDIF format | AUX4, AUX5 |
| ADAT3 … ADAT8 | ADAT 3 … 8 | optical input in ADAT format | AUX6 … AUX11 |
| **Outputs** | | | |
| AN1/2 | Main | the main outputs, usually speakers | AUX0, AUX1 |
| PH3/4 | Phones | the headphone outputs | AUX2, AUX3 |
| AS1/2, ADAT3/4 … | S/PDIF, ADAT | the optical output | AUX4 … AUX11 |

Outputs come in two forms. **AN1/2** is the main output itself. **PCM AN1/2**
(`pcm-an1`, `pcm-an2`) is a playback channel: what the computer plays on
channels 1 and 2. A playback channel is silent until the Babyface's mixer
routes it to an output, and bbfmix's mixer is where you set that up. The usual
routing sends each playback pair to its own output: PCM AN1/2 to Main, PCM
PH3/4 to Phones.

In PipeWire (with the Babyface in the **Pro Audio** profile) the channels
are only numbered `AUX0` and up. That is why bbfmix makes virtual devices with
readable names on top of them.

In PC mode, the driver package from 0.2.14 on names the ports after the
channels (`playback_PH3` instead of `playback_AUX2`; IN3 and IN4 are `AN3` and
`AN4` there, and bbfmix accepts `an3` and `an4` too). bbfmix's virtual devices
work with either, and the routing screen shows the port names in use.

### 1. The mixer

Route each playback pair to its output, left to left and right to right:

```bash
bbfmix set main pcm-an1 0 --pan l100
```

```bash
bbfmix set main pcm-an2 0 --pan r100
```

```bash
bbfmix set phones pcm-ph3 0 --pan l100
```

```bash
bbfmix set phones pcm-ph4 0 --pan r100
```

Optionally, hear your microphone in the headphones with no delay, straight
through the hardware mixer:

```bash
bbfmix set phones mic1 -20
```

If the microphone needs phantom power (condenser microphones do; most dynamic
ones don't), turn on 48V. Set the mic gain with the knob on the unit, or with
`bbfmix set mic1 gain 30`.

```bash
bbfmix set mic1 48v on
```

Save it all as a preset, and make it the active preset, which hotplug applies
whenever the Babyface is plugged in (applying it changes nothing now, as the
mixer already matches):

```bash
bbfmix preset save desktop
```

```bash
bbfmix preset apply desktop
```

The same works in the mixer: `Tab` picks Main or Phones, `+` adds a source,
`,` and `.` pan it, and `p` then `n` saves the preset and makes it active. In PC mode, playback
comes in pairs, so the route is one line per output:
`bbfmix set main pcm-an12 0` and `bbfmix set phones pcm-ph34 0`.

### 2. Virtual devices in PipeWire

Add this to `~/.config/bbfmix/config.toml`:

```toml
[[pipewire.sink]]                    # apps play into it
name = "desktop"
description = "Desktop"              # the name apps show
playback = ["pcm-ph3", "pcm-ph4"]    # the headphones (via the mixer above)
default = true

[[pipewire.sink]]
name = "speakers"
description = "Speakers"
playback = ["pcm-an1", "pcm-an2"]    # the main outputs

[[pipewire.source]]                  # apps record from it
name = "mic"
description = "Microphone"
inputs = ["an1"]                     # Mic 1, on both sides
default = true
```

Then write PipeWire's file and restart PipeWire, which briefly stops all
audio:

```bash
bbfmix pw generate
```

```bash
bbfmix pw restart
```

Apps now see "Desktop", "Speakers" and "Microphone", with Desktop and
Microphone as the defaults. The Routing screen (`R`) does the same and shows
which output each device ends up on. A source can mix several inputs: with
`inputs = ["an1", "in4"]`, Mic 1 and Line 4 make up one microphone.

## USB modes

The Babyface has two USB modes, and bbfmix works in both. The mode is chosen on
the unit, not in software: unplug the USB cable, hold SELECT and DIM, plug it
back in, and let go once it has started. The same switches back.

| | Class-compliant mode | PC mode |
|---|---|---|
| USB id | `2a39:3fb0` | `2a39:3fc0` |
| Driver | `snd-usb-audio`, in the kernel | [`snd-usb-babyface-pro`](https://github.com/ismail-bahloul/babyface-pro-linux), out of tree (AUR: `snd-usb-babyface-pro-dkms`) |
| Channels | 12 in, 12 out | 14 in, 14 out (13/14: the FX bus) |
| Mixing | every channel on its own, with pan | analog inputs mono; digital inputs and playback as stereo pairs with a balance |
| Extras | none | EQ and low cut on the four analog inputs, trim, phase, width, DIM, mono, Main Out, cue, loopback (DSP screen, `bbfmix settings`) |
| Quirks | a kernel bug can break a route until replug (bbfmix avoids it) | none known |

`bbfmix mode` shows the unit's mode, whether the PC-mode driver is installed
and loaded, and how to install it, switch, and undo both; `w` on the Setup
screen shows the same. bbfmix never installs anything or runs `sudo` itself.

What changes with the mode:

- **What you hear.** When the PC-mode driver loads, it sets its own mix (every
  playback pair into every output). If you have saved a preset in PC mode,
  the hotplug service applies it on plug-in.
- **Presets** record the mode they were saved in, and each mode has its own
  active preset. A preset from the other mode is translated where that is
  exact (a left channel panned fully left plus its right channel panned fully
  right becomes a stereo pair, and back). If parts of it can't be translated,
  `preset apply` lists them and refuses unless you add `--other-mode`.
- **PipeWire** node names differ between the modes. In PC mode, pick the
  **Pro Audio** profile for the Babyface once. The virtual devices wait for
  the Babyface's nodes instead of falling back to other devices. After a
  switch, the hotplug service moves the generated file to the new nodes and
  restarts PipeWire (`bbfmix pw follow` does the same by hand).
  PC mode mixes playback channels only as stereo pairs (PCM AN1/2, PCM
  PH3/4, ...), so a virtual output that should work in both modes plays on
  one pair, such as `pcm-ph3` and `pcm-ph4`, not one channel each of two
  pairs.
- **A running mixer** follows the switch: it starts again for the new mode.

- **Gain wheel (PC mode):** if turning it changes nothing, the driver doesn't
  know which input the unit's SELECT is on, as after a replug. Press IN until
  the pair is lit, press SELECT once, and set "AN1/2 gain wheel" on the DSP
  screen (or `bbfmix set an12-wheel left`; `in34-wheel` for IN3/4) to the lit
  input. From then on the SET button also switches the 48V of the selected
  mics. Presets don't save this.

PC mode in bbfmix is new: it is tested on one unit. The EQ and low-cut values
were measured on it; the DIM amount still comes from the driver's range
rather than from listening (bbfmix marks it with `*`). `--fake-pc` runs any command against a simulated unit in PC
mode.

## Command line

Everything the TUI does also works from scripts:

```bash
bbfmix dump                         # the whole mixer
bbfmix set phones in4 -12 --pan l30 # route Line 4 to the phones
bbfmix set mic1 48v on
bbfmix settings                     # PC mode: EQ, low cut, trim, width, DIM, mono, loopback
bbfmix set an1-eq1-gain +3          # PC mode: one of those
bbfmix set an12-wheel left          # PC mode: the input SELECT is on, for the gain wheel
bbfmix preset save desktop
bbfmix preset apply desktop
bbfmix pw generate --dry-run        # the PipeWire file and its diff
bbfmix pw restart                   # restart PipeWire, set the defaults
bbfmix pw status                    # what of PipeWire is there
bbfmix pw follow                    # after a mode switch: move the file to the new nodes
bbfmix mode                         # USB mode (class-compliant or PC mode) and its driver
```

`bbfmix --help` and `bbfmix <command> --help` list the rest. `--fake` runs any
command against a simulated Babyface, which is handy for trying things out.

## Safety

- Levels above 0 dB need `--allow-boost`.
- In the mixer, 48V asks before it turns on.
- Switching the unit to PC mode changes what you hear (see above). Turn the
  volume down first.
- Front-panel changes (knob, gains) can't be seen from Linux in
  class-compliant mode. bbfmix shows them as unknown until you set them in
  bbfmix. In PC mode, bbfmix sees the volume and gain wheel (see "Gain wheel"
  above).

## Files

| What | Where |
|---|---|
| Settings, PipeWire profile | `~/.config/bbfmix/config.toml` |
| Presets | `~/.config/bbfmix/presets/` |
| Sync state, log | `~/.local/state/bbfmix/` |
| Generated PipeWire config | `~/.config/pipewire/pipewire.conf.d/60-bbfmix.conf` |

## Trouble

- `bbfmix debug-info` prints what is useful for a bug report: versions, the
  device, config, hotplug, PipeWire and the last log lines. It contains your
  device's serial number and your home path; read it before posting.
- No Babyface found although it is plugged in: `bbfmix mode` shows whether the
  unit is in RME's PC mode, which needs an extra driver, and how to switch it
  back (hold SELECT and DIM while plugging in the USB cable).
- The log is `~/.local/state/bbfmix/bbfmix.log`. Run a command with `-v`, or
  set `BBFMIX_DEBUG=1`, for details.
- "broken route" means a kernel bug sends that route's changes to the wrong
  place. Unplug and replug the Babyface; bbfmix avoids causing it. See
  [docs/hardware.md](docs/hardware.md).

## Licence

GPL-3.0-or-later. See [LICENSE](LICENSE).
