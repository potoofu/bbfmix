# bbfmix

A terminal mixer and routing tool for the RME Babyface Pro (FS) on Linux.

The Babyface runs in class-compliant mode on Linux, and the kernel exposes its
hardware mixer as ALSA controls. bbfmix gives that mixer a usable interface
(routes, pan, levels, gains, 48V), saves and restores presets, re-applies them
when the device is plugged in, and generates the PipeWire config for your
virtual sinks and sources.

**Status:** planning. Nothing to install yet. See [docs/SPEC.md](docs/SPEC.md).

## Requirements (planned)

- Linux with kernel 5.10 or newer
- RME Babyface Pro or Babyface Pro FS in class-compliant mode
- PipeWire with the `pro-audio` profile on the Babyface (for the routing part)
