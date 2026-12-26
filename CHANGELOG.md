# Changelog

## 0.2.1 (2026-12-26)

Quicker with long mixes.

- FLAC export uses all processors, about three times as fast
- At a new tempo only what is heard of a tune is rendered, not what was trimmed off its end; silent voices are left out
- Less memory while rendering
- *Blend in* and *Blend all* say which tunes now run more than 12 % faster or slower than written

## 0.2.0 (2026-12-26)

Transitions are easier to build.

- *Blend in* lets one tune pass into the next: same tempo, bar on bar, faded, the basses changing over in the middle; 2 to 32 bars long. *Blend all* does it for the whole mix, *Hear it* plays the transition
- Cues, which say where a tune comes in and goes out, and to which clips and edges snap
- *Bar starts here*, tapping the beat, and moving a tune by a beat or by 5 ms
- *Match key* changes the pitch as little as possible so that the key fits the tune before
- Tempo and key beside the search hits, found in the background; fitting tunes are highlighted and can come first
- Fixed: the bars were counted one beat late

## 0.1.0 (2026-12-25)

The first release.

- A timeline for C64 SID tunes, with mute, solo and volume for every tune and every SID voice
- Volume and tempo curves; the pitch stays or follows the tempo, as on a turntable
- *Match tempo* takes the tempo of the tune before and puts beat on beat; tempo and key are estimated
- Loops for a whole tune or for one voice alone, snapped to the beat
- An equaliser with three bands and a DJ filter for every tune, as sliders and as curves
- Search in HVSC and in folders of your own, by title, author, year and STIL text
- Export as WAV, FLAC and MP3, also from the command line
- Packages for Windows, Linux and macOS that need nothing installed

The packages are not signed. The README in each one says how to start it all the same.
A few tunes need the ROMs of the C64, which are not included.
