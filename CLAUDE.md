# bbfmix

Terminal mixer and routing tool for the RME Babyface Pro (FS) on Linux: a C#
replacement for bbfpromix plus the user's PipeWire link scripts.

- Plan, design and milestones: [docs/SPEC.md](docs/SPEC.md). Work milestone by
  milestone and tick off items as they are done.
- Device and driver facts: [docs/hardware.md](docs/hardware.md). Add new
  findings there, and mark anything not confirmed on hardware as unverified.
  The user's own setup and migration notes are in `docs/hardware.local.md`
  (not in git, like `CLAUDE.local.md`); keep personal details out of the repo.

## Stack

C# / .NET 10, Terminal.Gui v2, System.CommandLine, Tomlyn, xUnit. ALSA through
P/Invoke into `libasound.so.2`; never by running `amixer` or `alsactl`.

## Commands

```bash
dotnet build
```

```bash
dotnet test
```

```bash
dotnet run --project src/Bbfmix -- --fake dump
```

Logs: `~/.local/state/bbfmix/bbfmix.log` (`-v` or `BBFMIX_DEBUG=1` for details);
`bbfmix debug-info` collects the state for a bug report.

## Conventions

- File-scoped namespaces, nullable enabled, 4-space indent.
- Everything outside `Bbfmix.Core/Devices` uses `IMixerDevice` and typed
  channels. A mode's control names, scales and driver quirks live only in its
  own folder (`Devices/ClassCompliant`, `Devices/Pro`); `MixerDevices` picks
  the implementation. `ArchitectureTests` checks this.
- All dB/raw and pan maths in one place, with unit tests.
- Tests use `FakeMixerBackend`. No test may need the device.

## Safety rules (real hardware)

The Babyface is the user's only audio interface and is in use while you work.
Writes change what they hear, possibly on headphones.

- Before the first write to the real device in a session, back up the state:
  `alsactl store -f ~/bbf-backup-<date>.state <card id>` (the real card id is
  in CLAUDE.local.md), and tell the user where it is.
- Ask before writing to the real device. Prefer `--fake`.
- Never write a route or output level above 0 dB (32768) on real hardware
  unless the user asks for it.
- When testing writes on hardware, use routes to unused outputs (ADAT, S/PDIF)
  unless the user says otherwise.
- Don't edit the user's existing PipeWire, WirePlumber or systemd files. bbfmix
  only writes its own generated file; migration happens in M4, with the user.
