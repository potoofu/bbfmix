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
- **A running mixer** follows the switch: it starts again for the new mode.

PC mode in bbfmix is new: it is tested on one unit, and some of the EQ's
units come from the driver's ranges rather than from listening (bbfmix marks
them with `*`). `--fake-pc` runs any command against a simulated unit in PC
mode.

## Command line

Everything the TUI does also works from scripts:

```bash
bbfmix dump                         # the whole mixer
bbfmix set phones in4 -12 --pan l30 # route Line 4 to the phones
bbfmix set mic1 48v on
bbfmix settings                     # PC mode: EQ, low cut, trim, width, DIM, mono, loopback
bbfmix set an1-eq1-gain +3          # PC mode: one of those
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
  class-compliant mode (in PC mode, not checked yet). bbfmix shows
  them as unknown until you set them in bbfmix.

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
