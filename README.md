# SidMixMe

Arrange C64 SID tunes on a timeline and mix them into a set, voice by voice.
For Windows, Linux and macOS. **Early state: usable, checked on Windows, Linux and macOS (Apple silicon).**

- Search HVSC and your own folders, listen, and put tunes on the timeline.
- Mute, solo and volume curves for the whole tune and for each SID voice.
- Tempo curves, with the pitch kept or following like on a turntable; semitones on top.
- Loops for the whole tune or for one voice alone, snapped to the beat.
- Tempo and key are estimated; *Match tempo* takes over the tempo of the tune before.
- Equaliser (bass, mid, treble) and a filter for each tune, as sliders and as curves.
- Export as WAV, FLAC or MP3 (320 kbit/s).

| Key | |
|---|---|
| Space, Home | play or stop, to the start |
| 1 2 3 4 | move, volume, tempo, loop |
| 5 6 7 8 | curves for bass, mid, treble, filter |
| Ctrl+Z, Ctrl+Y | undo, redo |
| Ctrl+wheel, F | zoom, show everything |
| Shift while dragging | no snapping |

A tune can be played while it is still being rendered. After a change of tempo a
stretched preview plays until the exact rendering is ready; the export always waits
for the exact one. Renderings are cached (20 GB at most) in `SidMixMe/cache` below the
local application data; the variable `SIDMIXME_DIR` moves that folder.

## How it works

1. **Record.** libsidplayfp runs the tune once, without sound, and every write to the
   SID registers is noted with its clock cycle (`SidRecording`).
2. **Change.** Tempo and pitch are changed in that recording, each without the other
   (`SidArranger`). The tempo only stretches the idle time between two calls of the
   play routine, as if the C64 called it more slowly.
3. **Render.** libresidfp plays the recording once for each voice. The voices that are
   not heard keep running, so sync and ring modulation survive. A further track per chip
   holds the rest: samples played through the volume register, and what the voices do to
   each other in the filter. All tracks together are exactly the original (`SidStems`).

## Building

The .NET 10 SDK is needed, and libresidfp 1.3 with libsidplayfp 3.2.

**Windows:** SidMe's `scripts/bootstrap-libsidplayfp-msys2.sh` installs the libraries in
MSYS2 UCRT64. Then, in an MSYS2 UCRT64 shell:

```bash
./scripts/build-native-msys2.sh
```

**Linux and macOS:** the first script fetches and builds the libraries into
`~/.local/sidfp`, once; it says which tools are missing.

```bash
./scripts/bootstrap-libsidplayfp-unix.sh
./scripts/build-native-unix.sh
```

and anywhere:

```bash
dotnet run --project src/SidMixMe.Gui
dotnet run --project tests/SidMixMe.Checks -c Release -- <HVSC folder> [ROM folder] [tune]
dotnet run --project tests/SidMixMe.Checks -c Release -- --mix
dotnet run --project tests/SidMixMe.Checks -c Release -- --gui <picture folder> a.sid b.sid
```

**Packages** that need nothing installed: `scripts/package.sh` builds the one of the system it
runs on (in Git Bash on Windows) into `artifacts/release`, and `scripts/try-package.sh`
unpacks it, exports a mix with it and starts it. The workflow *Packages* does both on
GitHub for Linux and macOS. `SidMixMe --export mix.sidmix out.flac`
(or `.wav`, `.mp3`) works without a window.

A few tunes need the ROMs of the C64: put them into `roms` below SidMixMe's folder in the
application data. They are never part of a package.

## Licence

GPL-2.0-or-later, like the libraries it uses.
