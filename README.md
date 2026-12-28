<p align="center"><img src="docs/images/icon.png" width="128" alt=""></p>
<h1 align="center">SidMixMe</h1>
<p align="center"><b>Mix Commodore 64 SID tunes on a timeline, voice by voice.</b></p>

<p align="center">
  <a href="https://github.com/mburgst/SidMixMe/actions/workflows/ci.yml"><img src="https://github.com/mburgst/SidMixMe/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/mburgst/SidMixMe/releases/latest"><img src="https://img.shields.io/github/v/release/mburgst/SidMixMe?color=4cb8ff" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/Windows%20%7C%20Linux%20%7C%20macOS-1c1f26" alt="Windows, Linux, macOS">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--2.0--or--later-blue" alt="License: GPL-2.0-or-later"></a>
</p>

![Three tunes on the timeline, each fading into the next](docs/images/timeline.png)

SidMixMe is a mixing program for SID music, in the spirit of the DJ programs that arrange
a set on a timeline instead of playing it live. A SID tune is not a recording but a
program, so SidMixMe can do what no audio editor can: mute one voice of a tune, loop only
its bass line, or play it faster without touching the pitch and without any stretching
artefacts, because the tune is simply played anew.

## What it does

- **Setlist.** Collect tunes first, put them in order by hand or by tempo and key, and turn them into a finished mix with one click.
- **Timeline.** Move tunes, or drag them in one by one, overlap them, trim them. Everything snaps to the beat.
- **Transitions.** *Blend in* lets the tune before pass into the chosen one: bar on bar, faded, with the basses changing over in the middle. Every tune keeps its own tempo, which glides from one to the other where they meet; or all run at the median. *Blend all* does it for the whole mix. The result is ordinary curves, which you can go on changing.
- **Cues.** Mark the places where a tune should come in or go out. Transitions and snapping use them.
- **Voices.** Mute, solo and a volume curve for every tune and for each of its SID voices. Tunes for several SID chips work too.
- **Tempo.** A tune can get steadily faster or slower, or follow a curve you draw, with the pitch kept or following like on a turntable, and semitones on top. *Match tempo* takes over the tempo of the tune before and puts beat on beat, and *Reset* gives a tune its original tempo back.
- **Loops.** For the whole tune or for one voice alone, while the others go on.
- **Effects.** An equaliser with bass, mid and treble, and a DJ filter, as sliders and as curves.
- **Chip sound.** 6581 or 8580, filter, combined waveforms and everything else [libresidfp](https://github.com/libsidplayfp/libresidfp) lets one set, for each tune. SIDLite, the small emulation in libsidplayfp, is there as a second engine.
- **Browser.** Search [HVSC](https://www.hvsc.c64.org/) and your own folders by title, author, year and STIL text, and listen before you add.
- **Tempo and key** are estimated for every tune, for search hits too. Tunes that go with your mix are highlighted, and *Match key* shifts the pitch just enough to make two keys fit. If the beat is wrong or was not found, tap it.
- **Export** as WAV or FLAC with 24 bits, or as MP3 with 320 kbit/s.

A loop on the third voice only, while the other two go on:

![A loop on one voice](docs/images/loop.png)

How the chip sounds, tried out while the tune plays:

![Chip sound](docs/images/sound.png)

Filter curves that hand one tune over to the next:

![Filter curves](docs/images/filter.png)

## Download

Get the package for your system from the [latest release](https://github.com/mburgst/SidMixMe/releases/latest).
Nothing else has to be installed.

| System | Package | Start |
|---|---|---|
| Windows 10 and 11 | `SidMixMe-…-win-x64.zip` | `SidMixMe.exe` |
| Linux, x64 | `SidMixMe-…-linux-x64.tar.gz` | `./SidMixMe` |
| macOS 14 or newer, Apple silicon | `SidMixMe-…-osx-arm64.zip` | `SidMixMe.app` |
| macOS 14 or newer, Intel | `SidMixMe-…-osx-x64.zip` | `SidMixMe.app` |

The packages are not signed. Windows asks once: *More info*, then *Run anyway*. macOS
refuses the first start; allow it under *System Settings, Privacy & Security, Open
Anyway*, or in the Terminal:

```bash
xattr -dr com.apple.quarantine /Applications/SidMixMe.app
```

## Your first mix

1. Choose **Add SID files…** (Ctrl+I) and pick one or more files, or drop them into the empty window. To browse a collection, choose **Folders…** and add your HVSC or personal folders. **Listen** previews a search result. Double-click to add it to the setlist.
2. Drag the setlist into order or use **Best order**. Use **…** beside a tune (F2) to pin its position or give it an individual length. Right-click a tune to pick another song. **Fits** puts matches for the selected timeline tune or the last tune in your setlist first.
3. Choose **Glide** or **Median** below the timeline. **Options…** sets the maximum length per tune, the number of bars in each transition and the bass swap.
4. Press **Make the mix**. Once a timeline exists, this button becomes **Rebuild mix** and replaces it with a new mix from the setlist. Ctrl+Z reverses the entire operation.
5. Press Space to play. In the timeline overview, **Hear** starts just before a tune comes in. **Transitions** (Ctrl+T) lists every pair and explains any warnings. Choose **Loop** to repeat the transition while editing. Space stops the preview.
6. Save a `.sidmix` to continue later or choose **Export…** for audio or a portable project.

**Example mixes…** offers five arrangements to try with your HVSC. They contain no music.

**Best order** keeps the first tune and every pinned position (•) in place. Each occurrence of a tune
can have its own setting. Choose the project length, the whole tune or a limit in seconds of source
music. Playback time can differ because of tempo changes, phrase boundaries and overlaps.

### Small screens

On a 1024 × 768 desktop the window leaves room for the taskbar or dock. Drag the divider
below the tempo controls to give the timeline or the lists more room.

Select a tune to open the compact editor on the right. **Mix** holds the transition,
volume, tempo and pitch. Choose **Effects** for EQ and filter, **Beat & key** to match
tunes or set cues, and **Voices** for the song, chip sound and individual voice controls.
For tunes with extra voices, scroll vertically with Alt + mouse wheel or use V and Shift+V
in Volume or Loop mode. Enlarging the window brings the sections back together.

### Tempo and transitions

With **Glide**, a set of 94, 120 and 120 BPM plays at those three base tempos. The first
transition gradually moves from 94 to 120. **Median** targets 120 BPM for all three.
Half and double time count as equivalent. The cyan BPM display follows the playhead,
including tempo curves. During an overlap it follows the tune with the highest voice gain.

**Options… → Tempo limit** restricts automatic changes to ±6%, ±10% or ±15% of each
tune's original tempo. **Unlimited** preserves the previous behaviour. At ±15%, 94 and
120 BPM can meet in time. At ±10%, their ranges have no common tempo, so the mix
uses a short free fade. The transition list shows where and why this happens.

To apply new settings to an existing timeline, use **Blend all**. This keeps speeds
set by hand. **Reset** (R) restores the selected tune. **Reset all tempos** (Shift+R)
restores the original speeds and switches the project back to Glide. Both keep existing
transitions aligned. **Base tempo** sets a tune's speed, **End tempo** makes it gradually
speed up or slow down. Use **Tempo** (3) to draw a custom curve.

If the bars do not meet, place the playhead on the first beat of a bar, press **Bar starts
here**, then **Blend in**.

**Passing a mix on.** A `.sidmix` file is JSON. It names tunes of the HVSC by their path in the
collection, so it opens on any computer that has one; tunes from other folders are kept with
their full path. To send everything at once, choose *Project with its tunes, 7z* under
**Export…**: mix, playlist and tunes in one file, which **Open…** unpacks and opens again.
You can also export a setlist before building the timeline. Both project formats remember
the setlist order, length limit, tempo mode, transition length and bass swap. Older projects
without these settings use your local defaults. The tunes belong to their authors, so
mind whom you pass them to.

**Recent** (Ctrl+Shift+O) lists the last ten projects. An imported package opens from
its unpacked folder the next time. Package import and export run in the background.
Use **Cancel** next to the progress bar to stop. Export takes a snapshot, so edits made
during packing stay in the editor. Opening a package also protects edits made during import.

SidMixMe keeps up to five local autosaves of unsaved changes, checking every two minutes.
If the app closes unexpectedly, the next normal start offers recovery. Choose a version
to open as a new mix, then save it under a new name. **Recent → Recover an autosave…**
also opens the backups. Saving or deliberately discarding changes clears the session's backups.
Autosaves contain the project and paths to the tunes. Keep the SID files in place.

![Searching the collection](docs/images/search.png)

Everything works by mouse and by key. F1 shows all keys, a right-click on a tune what can
be done with it. The ones to begin with:

| Key | |
|---|---|
| Space, Home, End | play or stop, to the start, to the end |
| Ctrl+Left, Right | playhead by a beat, with Shift by a bar |
| Up, Down | choose a tune |
| Left, Right | move it by a beat, with Alt by 5 ms |
| Ctrl+Up, Down | move it to another lane |
| I, O, D | cut off its start, its end, or divide it at the playhead |
| L | loop four bars; after 4, Shift+Left and Right change its length, Alt+Up and Down the repeats |
| M, S; Alt+1 to 8 | mute and solo the tune; a voice, with Shift solo |
| X, P | blend in, hear the transition |
| Shift+P, Ctrl+T | repeat a transition, review all transitions |
| F2 in the setlist | edit tune length and pin position |
| Ctrl+Shift+O | recent projects and recovery |
| Ctrl+I, Ctrl+M | add SID files to the setlist, make or rebuild the mix |
| R, Shift+R | restore original tempo for one tune or all tunes |
| H, K, E | match the beat, match the key, chip sound |
| 1 to 8 | move, volume, tempo, loop, bass, mid, treble, filter |
| Alt+Up, Down | bend the curve at the playhead |
| V | in volume and loop: go on to the next voice, for its own curve and loop |
| C, B, T | cue, a bar starts here, tap the beat |
| Ctrl+Z, Ctrl+Y | undo, redo |
| Ctrl+wheel, F | zoom, show everything |
| Shift while dragging | no snapping |

On a Mac, Cmd does the same as Ctrl. `SidMixMe --export mix.sidmix out.flac` (or `.wav`,
`.mp3`, `.7z`) exports without opening a window.

## Good to know

- **C64 ROMs.** A few tunes need them. They are copyrighted, so they are not included. If
  you have them, put `kernal-901227-03.bin`, `basic-901226-01.bin` and
  `chargen-901225-01.bin` into the folder `roms` in SidMixMe's application data; the
  README in the package names it for your system.
- **Preview.** A tune can be played while it is still being rendered. After a change of
  tempo a stretched preview plays until the exact rendering is ready. The export always
  waits for the exact one.
- **Audio and cache.** Click the audio status at the bottom right for each tune's progress,
  any errors and the cache limit (1–50 GiB, default 20 GiB). The counts cover distinct
  renderings, including originals and tempo or pitch changes. Files in use may temporarily
  exceed the limit. The cache lives in `SidMixMe/cache` below the local application data.
  The variable `SIDMIXME_DIR` moves that folder.
- **Rights.** The music belongs to its composers. Ask them before you publish a mix.

## How it works

1. **Record.** [libsidplayfp](https://github.com/libsidplayfp/libsidplayfp) runs the tune
   once, without sound, and every write to the SID registers is noted with its clock cycle.
2. **Change.** Tempo and pitch are changed in that recording, each without the other. The
   tempo only stretches the idle time between two calls of the play routine, as if the C64
   called it more slowly.
3. **Render.** [libresidfp](https://github.com/libsidplayfp/libresidfp) plays the recording
   once for each voice. The voices that are not heard keep running, so sync and ring
   modulation survive. A further track per chip holds the rest: samples played through the
   volume register, and what the voices do to each other in the filter. All tracks
   together are exactly the original.
4. **Mix.** Volume, equaliser and filter work on the voices in floating point. A limiter
   that hears peaks coming keeps the sum below full scale.

## Building

The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) is needed, and the
native libraries, which these scripts fetch and build once. They say which tools are missing.

```bash
# Windows: in an MSYS2 UCRT64 shell, with mingw-w64-ucrt-x86_64-lame for MP3
./scripts/bootstrap-libsidplayfp-msys2.sh && ./scripts/build-native-msys2.sh

# Linux and macOS; the second is only needed when the system has no LAME
./scripts/bootstrap-libsidplayfp-unix.sh
./scripts/build-lame-unix.sh
./scripts/build-native-unix.sh

# then, everywhere
dotnet run --project src/SidMixMe.Gui -c Release
```

The checks make their own tunes, so they need neither HVSC nor ROMs:

```bash
dotnet run --project tests/SidMixMe.Checks -c Release -- --mix               # mixer, effects, export
dotnet run --project tests/SidMixMe.Checks -c Release -- --setlist <folder>  # setlist and transitions without a sound device
dotnet run --project tests/SidMixMe.Checks -c Release -- --gui <folder>      # the window, with pictures
dotnet run --project tests/SidMixMe.Checks -c Release -- --set <folder> <tunes>  # a whole mix of real tunes, with times
dotnet run --project tests/SidMixMe.Checks -c Release -- <HVSC> [ROMs] [tune]  # the core, against libsidplayfp
```

`scripts/package.sh` builds the package of the system it runs on, and
`scripts/try-package.sh` unpacks it and tries it out.

## Thanks

To the authors of [libsidplayfp and libresidfp](https://github.com/libsidplayfp),
to Hermit (Mihály Horváth), whose cRSID its SIDLite is
based on, to the authors of [Avalonia](https://avaloniaui.net/), [miniaudio](https://miniaud.io/) and
[LAME](https://lame.sourceforge.io/), to the team of the
[High Voltage SID Collection](https://www.hvsc.c64.org/), and to everyone who wrote music
for the C64. If you only want to listen, have a look at
[SidMe](https://github.com/mburgst/SidMe), the player this grew out of.

## Licence

GPL-2.0-or-later, see [LICENSE](LICENSE). What the packages contain besides is listed in
[THIRD-PARTY.txt](packaging/THIRD-PARTY.txt).
