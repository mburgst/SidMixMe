<p align="center"><img src="docs/images/icon.png" width="128" alt=""></p>
<h1 align="center">SidMixMe</h1>
<p align="center"><b>Mix Commodore 64 SID tunes on a timeline, voice by voice.</b></p>

<p align="center">
  <a href="https://github.com/mburgst/SidMixMe/actions/workflows/ci.yml"><img src="https://github.com/mburgst/SidMixMe/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/mburgst/SidMixMe/releases/latest"><img src="https://img.shields.io/github/v/release/mburgst/SidMixMe?color=4cb8ff" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/Windows%20%7C%20Linux%20%7C%20macOS-1c1f26" alt="Windows, Linux, macOS">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--2.0--or--later-blue" alt="License: GPL-2.0-or-later"></a>
</p>

**[Download](https://github.com/mburgst/SidMixMe/releases/latest)** · [Project page](https://mburgst.github.io/projects/sidmixme/) · [All projects](https://mburgst.github.io/)



![Three tunes on the timeline, each fading into the next](docs/images/timeline.png)

SidMixMe is a mixing program for SID music, in the spirit of the DJ programs that arrange
a set on a timeline instead of playing it live. A SID tune is not a recording but a
program, so SidMixMe can do what no audio editor can: mute one voice of a tune, loop only
its bass line, or play it faster without touching the pitch and without any stretching
artefacts, because the tune is simply played anew.
<details><summary>Animated example · Crossfading two tracks</summary>

![Crossfading two tracks (illustration)](https://mburgst.github.io/images/SidMixMe-demo.gif)

</details>


## What it does

This guide covers **SidMixMe 0.5.19**. See the [changelog](CHANGELOG.md) for what's new in this version.

- **Setlist.** Collect tunes, check how well each pair fits and see how long the mix is likely to run. Arrange the tunes by hand or use **Best order**.
- **Timeline.** Move tunes, or drag them in one by one, overlap them, trim them. Everything snaps to the beat.
- **Transitions.** *Blend in* lines up the bars of two tunes and draws the volume, tempo and bass curves. *Blend all* does it for the whole mix. Loop a transition, try a preset or edit the curves yourself.
- **Cues.** Mark the places where a tune should come in or go out. Transitions and snapping use them.
- **Voices.** Mute, solo and a volume curve for every tune and for each of its SID voices. Tunes for several SID chips work too.
- **Tempo.** A tune can get steadily faster or slower, or follow a curve you draw, with the pitch kept or following like on a turntable, and semitones on top. *Match tempo* takes over the tempo of the tune before and puts beat on beat, and *Reset* gives a tune its original tempo back.
- **Loops.** For the whole tune or for one voice alone, while the others go on.
- **Effects.** An equaliser with bass, mid and treble, and a DJ filter, as sliders and as curves.
- **Chip sound.** Choose reSIDfp or SIDLite, a 6581 or 8580, filter settings and combined waveforms for each tune. Both engines run in C# through [SidPlayFpNet](https://github.com/mburgst/SidPlayFpNet).
- **Browser.** Search [HVSC](https://www.hvsc.c64.org/) and your own folders by title, author, year and STIL text. Star favourites, filter by tempo and key, and listen to individual songs within a SID file.
- **Tempo and key** are estimated for every tune, for search hits too. Tunes that go with your mix are highlighted, and *Match key* shifts the pitch just enough to make two keys fit. If the beat is wrong or was not found, tap it.
- **Export** as WAV or FLAC with 24 bits, or as MP3 with 320 kbit/s. Add tags, chapter times and separate files for individual tunes.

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
3. Choose **Glide**, **Median** or a **DJ** profile below the timeline. Under **Options…**, set the maximum length per tune, the tempo limit, the number of bars in each transition and whether to swap basses or match loudness.
4. Press **Make the mix** (Ctrl+M). Once a timeline exists, the button becomes **Update mix…**. You can keep your edits or start over. Compare the proposal and apply or cancel.
5. Press Space to play. In the timeline overview, **Hear** starts just before a tune comes in. **Transitions** (Ctrl+T) lists every pair and explains any warnings. Choose **Loop** to hear a transition repeatedly, or **Edit** to try changes. Space stops the timeline preview.
6. Save a `.sidmix` to continue later or choose **Export…** for audio or a portable project.

**Example mixes…** offers seven arrangements to try with your HVSC. They contain no music.
**Toggle — Padua SID Mix** uses ten of [Toggle's highest-rated C64 music releases](https://csdb.dk/scener/?id=13501&sort=votes),
including *Sensory Overload* with c0zmo. Open it with HVSC #86 or later and use the
timeline markers to jump to each tune. The playing order follows the music.

**Toggle — Padua DJ Mix** reworks the same ten SIDs on three lanes.
*64K Memory Lane* opens with all three voices. The kick from
*Dano En La Pintura* joins on bar five. Jump to
*Gray Matter* at 1:01 to hear its lead over the looping bass and drums from
*64K Memory Lane*. Open the voice controls on both clips to see where the
bass changes hands. At 5:39, mute the short *Friends / B groove* clip on
the third lane to hear what the loop adds to the break in *Shine Your Light*.
At 10:01, three beats of *To Absent Friends* fit four beats of *Tao Tao*.
Press **Ctrl+T** to see the nine main handovers or the eight samples.
Choose **All events** to see both in time order. Use **Go to** to select a
clip, or follow the ten timeline markers to jump between the main tunes.

For an immediate draft, choose **Quick Mix** or **Ctrl+Alt+M**. It uses
available estimates and leaves detailed analysis running. Play and edit the
draft while measurements finish. **Optimize mix** (**Ctrl+M** on a draft)
uses the complete measurements, your target duration and the active mix
options. Compare the proposal before applying it. Locks and manual edits
are preserved. The right-click menu on the mix button also offers these
actions.

Press **F6** to switch between **Guided** and **Expert**. Guided shows
the next step above the timeline. Leave **Keep current mix settings** selected
to change just the view, or pick a preset for the next mix. Save the panel
height, inspector tab, navigator and favourite commands as a named layout.
Star commands in **Ctrl+K**. The first six get **Ctrl+Shift+F5** through
**Ctrl+Shift+F10** in order.

In **Mix preview · Studio**, choose transitions, listen to or replace a DJ
sample and set a target time. Undo or redo individual decisions. **Apply**
transfers the result to the project in one undo step. **Cancel** leaves the
original mix alone.

Open **Drafts…** in Studio to save a named version, listen to a matching
handover or take it with **Use transition**. Resume a draft in Studio, or
choose **Open studio draft…** in **Ctrl+K** to open a separate project copy.
Drafts are local to this user profile and refer to source files on disk.
They contain the active setlist. Save the project to keep all lists.
After an interruption, check the recovery offer on the next launch.

For a group of handovers, open **Drafts… → Select transitions…**.
Check the conflicts, select compatible pairs, listen to the result and
apply the selection together. One draft undo restores the entire group.

Compare **Same tune** for a particular occurrence, **Same time** to check
what plays at a position, or **Same pair** to check a handover. Review
the changes, including entries only present on one side. **Blind** hides
the identities while you listen. Choose **Keep A** or **Keep B** to decide.

Select **Choose transitions…** in an update preview to compare the BPM, fade
length and level of each pair. Listen to the current or selected version,
choose the changes and optionally protect a pair after applying. For a faster
pass, right-click the mix button and choose **Optimize warnings only…**.
This starts from the current timeline. It keeps base speeds and order,
skips manual edits and leaves pending setlist changes for a full update.
Times of later unlocked tunes can move to keep their existing overlaps.

Right-click a setlist entry and choose **Must Play…**. Enter a start and
end in the original SID or load a timeline range inside one pass of the
tune. Press **Add range** for each highlight, then **Apply**. Overlaps merge.
Automatic cuts, crossfades and new DJ layers avoid these ranges. A highlight
can override a time limit. Check the duration in the preview if the mix runs
long, or resolve an incompatible locked trim before updating.

In **Move** mode, Alt-drag across a tune header to draw a Must Play range.
Drag the gold bracket to move it or either end to resize it. Use beat snapping,
hold Ctrl for bars or Shift for free placement. Esc cancels the gesture.
Click the bracket to loop the range. Red indicates a trim, fade or DJ layer
over the protected notes. Edits also update the linked setlist entry.

### Find a tune

The browser remembers your search, filters, order, page and selected song.
Typing a new query cancels the last search. Page changes reuse the last
complete sort while its inputs are unchanged.
While analysis runs, the browser groups new measurements and updates its
tempo, key and energy order. It follows the selected song across page
boundaries. Typing and playback take priority over background analysis.

Press **Ctrl+K** anywhere in the main window to search for a command.
Try `tempo`, `voice` or `export`. Use the arrows and Enter to run a command.
**Star** keeps a command near the top. The list also remembers recent
choices and explains what to select before using an unavailable action.

Open **Browse & mix** with **Ctrl+Shift+B**. Choose individual songs with
Ctrl or Shift, or work on all matching results across pages. Sort by tempo,
key, energy, stars or usage. You can apply tags, ratings and crate membership
in a batch. For a random selection, set a limit and use **Shuffle**.
**Skip repeats** checks the SID and subtune. **To setlist** appends songs.
**Auto-mix** appends them and builds a mix with the project's options.
For example, set a 60-minute target and filter a smart playlist to 120–135 BPM.

In **Collections** (Ctrl+Shift+F), choose **Library…** to export or merge a
personal library. The first run migrates existing personal details to
`library.sqlite`. A daily backup is kept when the database changes.
Use **Reconnect files** after moving your collection. The database holds
song information and file references. Transfer SID files separately.

Click the star beside a search result to keep a favourite. **Filter** offers **All tunes**,
**Favourites** and **Recently heard** (the last 50 files you previewed). You can combine
any of these with a composer, minimum or maximum BPM and a key such as `Am`.
**Reset** clears the filters. A ✓ beside a title means the file is already in the
setlist or on the timeline.

Press F2 in the search results, right-click a tune or choose **…** to pick a subtune.
Use **Listen** to try the songs and **Use song** to choose one for the next preview or
addition. Its number appears beside the title.

Open **Collections…** from **Filter** or press **Ctrl+Shift+F**. Choose a
song, create a crate, tick its membership and use **Save song**. You can
rate each subtune separately, write notes and add comma-separated tags.
The card records how often and when you added that song. These details
stay on this computer and follow the file path and song number.

For a smart playlist, set a search and filters such as 120–135 BPM, four
stars or **Never used**. Enter a name in **Tune filters** and choose
**Apply**. Reopen it from **Collections** to search with those rules again.
Deleting a crate leaves the SID files and your ratings intact.

BPM and key filters use analysed songs. Each filtered search checks up to 200
unanalysed matches in the background. Choose **Analyse more** for the next 200.
**Prev** and **Next** move through results in pages of 400 tunes.

For a complete tempo and key index, open **Folders… → Analyse library…** and choose
the HVSC or one of your own folders. Subfolders are included. Scan just the default
song in each SID or turn on **Include all subtunes**. Choose how much of one worker
to use (10%, 25%, 50% or 100%). At 25%, the worker rests for about three times
as long as it works. Playback, rendering and foreground searches have priority.

Close the dialog to keep scanning. Reopen it to check the file count, estimated
time remaining and errors, or to pause, resume or stop. On restart an unfinished
scan rechecks the folder, retaining a paused state. The file counter starts over,
but matching measurements are reused from the content cache. A new scan also
picks up changes, including replacements with the same file size and timestamp.
The new index groups songs by file and loads detail records on demand.
Run a scan to populate it after upgrading. Older analysis files lack a
machine identifier and remain separate.

### Find a tune between two others

Select the **second** tune in a setlist pair and press **F3**, or right-click
and choose **Find bridge before…**. SidMixMe looks across your personal folders
and HVSC, including results outside the visible search page. It uses your
subtune choices and remembered beat grids. The shortlist considers tempo, key
and the tempo limit on both sides. For example, 106 BPM might bridge the gap
from 94 to 120 BPM under a ±10% limit.

The two scores show how well each suggestion mixes in and out. The stronger
suggestions have two good transitions. The preview builds an automatic
arrangement with the setlist options, including the target duration, and
checks the actual fades, keys and loudness differences. **Hear first** and
**Hear second** loop the two handovers. Results appear as each pair is
checked. **Find more** continues with the next batch from the same shortlist.
The most recent arrangements are reused if the tunes, gap, beat grids,
analysis and project options still match.

Enable **Analysed subtunes** to include other measured songs from the
same SID. For wider coverage run **Analyse library…** with **Include all
subtunes** first. **Prefer favourites** puts starred files first on a tie.
**Skip repeats** omits subtunes already present in the setlist, including
copies under different filenames. **Insert** adds one entry
to the setlist. Apply **Update mix…** when you're ready to change the timeline.

### Plan the setlist

Click **2 Setlist** or search **Ctrl+K** for **Manage setlists…**.
Create or import a list, or activate one you already saved in this project.
The timeline stays in place. Select tunes in the active setlist to copy or
move them to another list. For full entry settings, exchange SidMixMe JSON.
M3U8 and CSV also carry paths and subtune numbers. Other players may ignore
the additional fields. These lists reference files. Use a project package
to include the SID files.

Select another list and choose **Compare & merge…**. Compare durations
and repeated occurrences, including different settings for the same
subtune. Bring selected entries across or create a combined setlist.
Choose A or B for the playing order. Unmatched occurrences from the
other list go at the end. The ↕ mark compares the order of common
occurrences, ignoring additions. Select a match and use **Choose fields…**
to take B's tempo limits, cues, level or duration and pin. **Entire entry**
also takes its path and other settings. A remains the default for matches.
Check the estimated duration and average and lowest transition scores
before **Merge as new**. The two originals and the timeline stay in place.
One Undo removes the combined list.

Focus the setlist and press **Ctrl+F**, or use **Find in setlist…** on its
context menu. Combine a title, composer or filename with a subtune such as
`#2`, a BPM range, key and status filters. **Duplicates** compares SID contents
and subtune numbers, even for renamed copies. If a file is unavailable, the
search can still match its exact path. Double-click a result to reveal that
occurrence. **Select matches** selects the group for editing. Under
**Duplicates**, **Remove repeats…** asks before removing verified copies.
The first occurrence, pins, locks and Must Play ranges are kept.

The heading shows **Grid** while the player looks for the beat and key,
then **Details** while it measures loudness, sections and oscillator roles.
You can organise the setlist and drag tunes to the timeline during analysis.
Making the mix waits for the full results. A measured tune can skip both stages.
On a long uncached recording, ≈ marks an early estimate from the first 30
seconds. Grid detection uses up to 90 seconds while recording continues
in the same player. Manual tempo corrections take precedence. Setlist
estimates and duration trials reuse matching transitions, checking changes
to timing, neighbours, locks and project options.

To try a replacement, select one row and press **Shift+F3**. Compare the
incoming and outgoing transitions, listen to each original and alternative
and check the change in total duration. **Replace** in the setlist edits
the list only. Start from a linked tune's timeline menu to update the mix
and the setlist together. This requires an editable automatic slot.
Undo restores the previous state.

Use **Shift-click** for a range or **Ctrl-click** to add and remove individual
entries. **Ctrl+A** selects the setlist. Right-click a selection or press **F2**
to change its play times, pins and loudness choices. Leave any field on
**Keep** to preserve its value separately for each tune. For multiple entries you can
protect the original tempo or set separate slowdown and speedup limits
before building a mix. **Keep each** preserves individual values.
**Inherit** uses the existing general limit. Zero blocks that direction.

Drag the selection to move it as a block. **Alt+Up/Down** moves the selected
rows one place, **Ctrl+D** duplicates them after the last selected row and
**Delete** removes them. Each copy keeps its own identity, even when the same
subtune occurs several times. **Ctrl+Enter** appends the selection to the mix.
Each action takes one undo step.

When dragging, check the suggested slot, entry and exit scores and estimated
time difference. **Shift** while dropping opens **Preview move…**. You can
also open it from the setlist context menu. Select a position or choose
**Best position**. The colours indicate likely fit. The full preview builds
the proposed arrangement in the background. Use **Hear entry** and **Hear exit**
to check both sides of the group. **Move** changes the setlist. A regular drop
still moves the selection immediately.

Choose **Set A** and **Set B** to compare two slots. Each row shows the
handover ratings, BPM, key and duration change. Compare both entrances
with **A in** and **B in**, then the exits with **A out** and **B out**.
Use **Match level** for listening only. **Use A** or **Use B** applies
the saved position. **Move** applies the highlighted slot.

The dot beside each tune rates the transition **into** it. Green means a good fit,
amber means some adjustment, red means a difficult transition and grey means analysis
is still running. Hover over the row to see why. The setlist heading shows the total
source time and the estimated mix time (≈). Hover there for both figures in compact
windows. The estimate accounts for trims, tempo changes and overlaps. The timeline
shows the duration of the mix you actually built.

**Best order** keeps the first tune and every pinned position (•) in place. It weighs
tempo and the chosen limit, room to overlap, key and loudness. It tries to separate
repeated tunes. Press F2 in the setlist to pin an entry or choose its length. Each copy
can follow the project setting, play whole or have a limit in seconds of source music.

Use **Options… → Energy goal…** to guide Best order. Choose **Warm-up** for
a steady rise, **Party** for sustained energy, **Festival** for a peak and
cool-down, **Wave** for alternating peaks or **Custom** for five levels of
your own. A goal is a preference. Pins, protected transitions and the
duration target can leave a gap between the goal and the result.
Choose **Off** to return to the usual ordering.

**Options… → Match loudness** balances perceived volume when building the mix. It applies
one correction per tune, allowing headroom for peaks. Manual volume and curves stay
editable. Hover over the volume percentage to see the correction in dB. Use F2 in the
setlist and tick **Exclude from loudness matching** to leave a tune at its own level.

### Aim for a duration

Choose **Options… → Target time** for 15, 30, 45, 60 or 90 minutes or enter minutes
and optional seconds, such as `47:30`. The target belongs to this project. **No target**
returns to the normal length rules. Hover over the setlist time to see the estimate
and the difference from the target.

The planner varies the available play time of entries using the project default.
It measures the resulting overlaps and tempo curves, favours phrase boundaries
and can end the last automatic tune on a nearby beat. Individual lengths, whole
tunes and locked material take priority. If the set is too short, add more tunes
or raise the per-tune limit. If it is too long, check individual overrides and locks.

If the preview misses the target, open **Target assistant…**. Each option shows
its effect in seconds. Try a shorter intro or outro, remove a repeat, extend a
crossfade or add a repeated phrase on the beat grid. **Suggest** searches
for a combination in the background. A cut and an extension can work together.
**Clear all** lets you start manually. Selecting a different edit on the same
tune replaces the first. Compare A and B before **Use in draft**.
The assistant leaves manual edits, locks and hosts of DJ samples in place.
If no safe change gets closer, the original preview remains available.

Compare up to three suggestions. **Closest time** gives timing priority.
**Balanced** and **Musical fit** allow 0.5 and 2 seconds of leeway to
preserve phrases. Optionally enter a **Peak** and **Cool-down** in minutes
and seconds, then press **Suggest**. The planner uses the strongest measured
entrance and a later low-energy entrance as landmarks. These are preferences
and a protected passage can prevent an exact result.

### Update an existing mix

Right-click **Undo** or **Redo**, or press **Ctrl+H**, to browse named steps
in **Edit history**. The dot marks the current state. Pick a step and choose
**Go to state** or double-click it. You can move forwards again until you make
another edit. History is local to the open document. It retains up to 100 steps
using periodic checkpoints and compressed changes, with a 32 MiB target for
the stored data. The most recent edit can always be undone.
Faders and automation edits store just the affected controls in history.
Tempo and arrangement changes can move other clips and keep full checkpoints.

The symbol next to the row number compares this occurrence with the timeline.
**✓** means it is present, **+** means it is new, **Δ** marks a change of settings,
**↕** a change of order and **!** a transition warning. A padlock indicates a
protected tune or pair. Hover over the row for details. Double-click to reveal
the corresponding tune at its start, even if the same SID occurs more than
once. For a new tune, double-click adds it. **Add to mix** still adds a copy.

The setlist time shows **Δ** if changes are pending. Its tooltip includes
removed entries and changes to the project options. If you export audio now,
choose **Export timeline** to keep the current arrangement, or **Update mix…**
to review your changes first. Export again after applying the update.

**Best order** previews the current and proposed setlist as two automatic arrangements.
The first entry, pins and the positions of linked protected pairs stay in place.
Choose an entry and use **Hear current** or **Hear proposal** to loop its entrance.
**Apply** changes the order in the setlist only. To change the timeline too, use
**Update mix**. For updates and rebuilds, the comparison uses your actual timeline.
**Cancel** discards the proposal. Sorting and time estimates run in the background.

Press Ctrl+M after changing the setlist. **Update mix** keeps manual edits such as
cuts, effects and individual transitions. Keep the two tunes of a custom or locked
transition together in the setlist. **Rebuild all** replaces the timeline with a fresh
mix from the setlist. Ctrl+Z undoes either operation in one step.

Right-click a timeline tune and choose **Lock tune** to protect it during automatic
changes. **Lock transition** protects both tunes in the transition into the selected
tune. Unlock them from the same menu before editing the protected transition or
using **Rebuild all**.

### Small screens

The coloured strip below the timeline shows the entire mix, including the
playhead, markers and red ticks at transition warnings. Click to seek. Drag
the outlined view or use the wheel over the strip to scroll without moving
the playhead. **F** brings the whole timeline back into view.

Right-click this strip and choose **DJ** for three separate lanes. Click a
deck or sample to select it. Cyan indicates a layer, purple shows ducking and
green marks voice changes, loops and bass swaps. Gold marks Must Play ranges.
Check red conflicts before applying another transition. Hover for details.

Choose **Timeline**, **Tempo**, **Energy** or **Loudness** for the compact
view. Hover for values, click
to hear a passage during playback. Red vertical lines flag changes over 10%
between displayed tempo samples. Violet shading marks at least eight seconds
of very low activity or level. The curves follow the arrangement, including
fades, loops and tempo changes. Energy estimates SID activity from attacks,
noise and sustained voices. Loudness combines K-weighted source measurements
with fader levels. Both are estimates before effects and limiting. Use
**Check mix…** for final loudness. Missing measurements leave gaps.

Choose **Audio Check** from the strip menu to locate measured problems.
Red marks peaks and limiting, orange marks level or bass changes and
clicks, violet marks silence and blue marks stereo and mono compatibility
warnings. Hover for details, click to seek or double-click to loop.
The lighter background marks the measured interval for a range check.
**Measure whole mix…** rechecks the entire project. You can also find it
with Ctrl+K. Editing the mix invalidates the displayed warnings.

For a complete listening pass, choose **Guided audio check…** on the
strip or in Ctrl+K. **Play through** advances after each audible pass.
**Loop** repeats the current section. Long passages use overlapping sections
of up to twelve seconds. **Skip** leaves the warning pending. Choose
**Mark checked** or **Intentional** to record a decision in the project.
Clear **Hide reviewed** to reopen one. Changed audio through the warning
and its listening window can reopen it. Export still reports the warning.
**Diagnose…** lets you hear a proposed correction. Applying it makes one
undoable change and starts a fresh measurement.

On a 1024 × 768 desktop the window leaves room for the taskbar or dock. Drag the divider
below the tempo controls to give the timeline or the lists more room.

Select a tune to open the compact editor on the right. **Mix** holds the transition,
volume, tempo and pitch. Choose **Effects** for EQ and filter, **Beat & key** to match
tunes or set cues, and **Voices** for the song, chip sound and individual voice controls.
For tunes with extra voices, scroll vertically with Alt + mouse wheel or use V and Shift+V
in Volume or Loop mode. Enlarging the window brings the sections back together.

### Work with a group

Choose **Move** (1). Ctrl-click individual tunes, Shift-click a range or
drag a box from empty space. Ctrl+A selects all and Esc clears the group.
Drag the group, nudge it with the arrows or use Ctrl+Up/Down to change
lanes. Right-click for group locking. Ctrl+D copies the block to the end
of the timeline with internal transitions, curves and attached markers.
The copies are independent of the setlist. Delete removes the group.
Shift+Delete also closes a gap after a consecutive selection up to the
next protected tune or transition.

Press **Shift+L** on one tune to open **Loop assistant**. Compare passages
of 2, 4, 8, 16 or 32 bars. The ranking considers beat spacing, repeating
sections, changes in the voices and volume, and Loop cues. Check the
return with **Hear seam**. A high score cannot guarantee a clean splice.
Choose the play count and whether to shift following tunes, then apply
the loop in one undo step.

**Refine PCM** checks stereo and oscillator samples up to 5 ms either side
of the suggested return. Both ends move by the same number of samples to
preserve the period. Select an automatic fade, a hard cut or 1, 3, 5 or
10 ms. For a single voice, remove any whole-tune loop first and select
the oscillator. Its repetitions must fit inside the trimmed tune.

### Tempo and transitions

The timeline shows the current BPM in cyan, green for faster and amber
for slower. Wider strips show original → current → target and the percentage
change. Hover over the BPM for details or double-click it to reset the
tune. Locked transitions protect both neighbours.

**Roles…** or **Ctrl+Shift+U** opens a section-by-section estimate of bass,
drums, melody and arpeggios. Listen, check the confidence scores and correct
an oscillator where needed. Role solo and mute follow changes during the
tune. Automatic bass and melody fades follow these assignments. Explicit
voice numbers remain fixed.

Click **Tempo…** or right-click a tune and open **Tempo assistant…**.
Check the source tempo, base speed, local tempo, percentage change and
target at the playhead. You can set a different automatic limit for this
tune or protect its original speed. **Reset automatic** keeps your own
tempo edits. For instance, if a 94 BPM intro is followed by 120 BPM,
protect the faster tune and use a free fade when the tempos cannot meet.

Choose the incoming or outgoing fade. The chart compares both BPM bands.
White ticks show the source rates. Green marks shared tempos and red a
gap. For example, 94 and 120 BPM with a 10% limit leave 4.6 BPM between
103.4 and 108. Compare a free fade at original speed, **Staged tempo**
toward the closest allowed rates or a one-bar fade using **A · Current**
and **B · Edited**. **Find bridge…** opens two-sided auditions for an
eligible linked pair without committing the proposal. Setlist edits take
effect on the timeline when you build or update the mix.

Click a coloured voice section on the timeline to inspect its role and
confidence. Use **Remember corrections** to apply your changes to future
copies of that subtune on this computer. **Use saved** loads them into
an existing project.

Right-click a sample on the third lane and choose **Edit DJ sample…**.
Try a different source, voice, number of bars or repetition count.
Compare the timing and key indications, listen to A and B, then replace
only that sample. **Regenerate** looks for a fresh alternative.

Click the tempo readout or press **Ctrl+Shift+T** to compare original,
base, entry, main and exit BPM. Click the whole-tune graph to seek. The
readout follows the playhead. Amber segments mark automatic glides.
Select a tune and section to see the reason for
the change. **Set BPM** edits a point. **Original in section** restores the
interval. Set separate automatic limits for slowing down and speeding up.
Zero blocks that direction. An empty field inherits the existing limit.
For example, set slower to 4% to keep a 120 BPM tune at or above 115.2 BPM
when mixing it with a 94 BPM tune. Manual points retain their values.

Select **Edit curve…** to make a private draft. Click to add a point,
Shift-click to extend the selection and drag to move the group. Left and
Right select a point, Up and Down adjust the speed. Use **Set BPM** for an
exact value. **Draw ramp** replaces the points between the selection ends
with a linear, eased or S-shaped ramp. Red areas show where manual points
exceed automatic limits. **Original** restores original speed at selected
points. Delete or right-click removes points. Compare A and B before
applying. **Hold** keeps the tune's start, end or a handover at its current
project time. Review both neighbours and changes in gaps or overlaps.
With the start fixed, **Move later tunes** shifts subsequent tunes and
linked samples by the change in duration. Check for locked parts before
applying. Cancel discards the draft.

**Reset base** restores the tune's own speed and realigns the transitions.
A 120 BPM tune can still slow down briefly when it follows a 94 BPM intro.
Choose **Remove tempo changes** to also remove glides from this tune, or
**Clear tempo on all tunes** to do so throughout the mix. **Protect original**
keeps this speed for future updates and applies to the linked setlist entry.
Locked tunes and locked pairs are skipped. A large project shows progress
and offers cancellation. Undo takes the full operation back in one step.

Choose **DJ Classic**, **DJ Club** or **DJ Creative** to mix SID voices.
Club is the default profile for existing DJ mixes. Start with **16 bars** and
**Swap bass** under **Options…**, then choose **Make the mix** or **Blend all**.
Use **Transitions** (Ctrl+T) to find the looped voices and audition each pair.
You can edit their loops and volume points directly on the timeline.

DJ Mix checks gate attacks, noise bursts and sustained pitches for each
oscillator on the beat grid. It compares several entry and exit points,
preferring repeating rhythms, a clear incoming lead and a bass part ready
for the handover. For pitched voices it compares the notes sounding on
each beat of the repeated loop with the other tune, including transposition.
An identical key can still give a poor match when the figures move in
opposite directions. This can move the start past a sparse intro. Set a Mix In
or Mix Out cue to keep a particular entry or exit.

On the beat grid, **Break** marks a drop in activity over several bars.
**Recurring motif** marks a returning pitched phrase. **Possible refrain**
marks the strongest four-bar return after contrasting material. These
are estimates. DJ Mix favours breaks for extra samples and tries to
leave the refrain clear.

On a measured phrase, DJ Mix ranks eight approaches and tries to vary the
style from one transition to the next. **Groove Transfer** keeps the outgoing
rhythm longer. **Bass Exchange** hands the low end over earlier. **Call &
Response** looks for breaks in the incoming melody. **Drum Bridge** keeps the
drums playing under the next tune. **Breakdown** thins out the transition,
**Mashup** and **Harmonic Blend** allow more simultaneous pitched parts and
**Stutter Exit** favours short, gated fills. The Transitions list shows the
chosen style and the looped voices.

Select a tune and open **DJ style editor…** in **Ctrl+K**. The editor
prefers the incoming handover. Compare the bass change and voice loops on
the graph, listen to **A · Current** and **B · Draft**, or try another
style with **Regenerate**. **Apply** changes this pair. Tick **Lock this
pair** to protect it. Use **Set project mode** for future automatic mixes.
The planner weighs neighbouring styles, the energy goal and sample spacing
across the sequence. A failed audio check leaves other sources available.
Use **Retry audio** to try the affected pair again.

The initial ranking uses measured patterns. **Regenerate** includes stereo
auditions where the audio is available. Use **Previous**, **Next** or the
left and right arrow keys to compare up to three eligible versions. Review
their cues, tempo, overlap and trade-offs before choosing one.

Drag the bass handover or a loop handle on the graph. Changes snap to beats.
Hold Shift for bars. Pick a voice to set its loop length in beats, mute it in
B or **Reset part**. **Mono** and **Mute in B** affect only what you hear
during the comparison. Apply keeps your edits to the chosen transition.

Use **Events…** to find lead entries, answers, repeats and bass changes in
the selected take. Choose a marker and listen in context or **Isolate voices**.
**Re-evaluate** compares your edit with the generated take without resetting
the graph. Beat patterns and faders give an estimated fit out of 100 for
rhythm, bass, harmony, level and voices. A separate stereo penalty measures
the two decks when audio is available. Lower penalties are better.

In the DJ editor, select a bass exchange or a voice and choose **Keep part**
to protect its timing, loop and automation while regenerating the rest of
the handover. **Release parts** clears these choices. In **Events…** use
**Bar ratings** to find a crowded beat and compare activity around it.
Choose **Conflicts only** or use F3 and Shift+F3 to step between clashes.
**Soften clash** adjusts a competing voice for that bar where possible.
Compare **A · Before** and **B · Softer** during the loop, then choose
**Keep bar** or **Discard**. **Undo bar** takes back a kept correction.

**Check in mix…** renders the current handover and up to three drafts.
Switch takes at the same musical position and check warnings by ear.
All include extra layers, ducking, effects, gain and limiting. Temporary
preview mutes have no effect on measurements or saved edits. The renderer
shares source verification and the identical part before the first change.
For a fast first listen, **Hear entry** plays a **Quick cue** with up to
one second of lead-in. Earlier effects can still sound different in this
short preview. The full checks restore the complete signal history.
Each take becomes available as soon as its measurement finishes.

Choose **Blind…** when at least two measured takes are ready. The current
mix and available drafts appear in random order as A to D. **Match level**
affects only playback. Select a letter, then **Favourite & reveal** to
see the styles and ratings. **Select draft** returns to the editor without
changing the timeline.

A long shared lead-in saves mixer checkpoints about every 24 seconds.
After an interruption start the comparison again. SidMixMe verifies the
sources and resumes from a compatible checkpoint, preparing only the
remaining voices, echo tails and inputs needed for ducking. A change to
earlier audio or a corrupt checkpoint can require a longer replay. Clear
these states under **Manage cache…** with the other mixer checkpoints.

For three consecutive tunes with automatic handovers, the planner also
weighs the next transition. It favours room for the middle tune's melody,
a sustained bass phrase and a natural tempo change. Manual or locked
transitions keep their settings.

The planner compares pairs of oscillators across all chips, including
combinations of percussion, bass and pitched backing. Loops can start and
stop independently. When two parts repeat together, the planner can give
them a shared pickup, cycle and release. A three-beat figure can pair with
a six-beat figure, for example. Other voices can keep playing.

On a measured grid the planner looks for a distinctive two-bar figure in
the incoming tune. It works back from that figure to find a pickup and
can leave the old tune earlier to make room. It compares the opening,
middle and ending of a phrase. Longer overlaps get more credit when the
last bars bring a variation or a change of section. Earlier entries can
stay in the running when a quieter pickup leads into a strong hook.
The planner also looks ahead over eight to sixteen source bars across
the whole ensemble. It keeps a developing entry in contention when the
extra voices build up and stay active beyond a short overlap.

A pitched voice can enter at the cue over the old rhythm. The other
parts can wait for a rest, the end of the opening phrase or the bass
change. There is no three-voice limit. The planner weighs clashes using
register, harmony, relative levels and coincident attacks. On longer
overlaps another pitched part can play two, four or eight beats, or
two short phrases separated by a pause. The planner can leave it out.
If the accompaniment is still distant it looks for a responding figure
within two bars. The score for establishing the new tune depends on
eight consecutive beats with at least two active parts.

Up to two outgoing voices can take turns answering the incoming line.
Longer answers can shrink from eight beats to four and then two. A final
single beat or a short **Stutter Exit** fill can close the phrase. Another
option is to silence a drum loop for at least one bar, then bring it back
in phase for one cycle or a shorter fill. The planner discards loops with
less than a quarter beat of estimated audible repetition. It compares
pitch contours and attack patterns in a call and its reply, including
contrary motion. Quieter replies can taper away between accents. The
planner also tests pairs of voices on shared cycles of 3, 4, 6, 8 or
12 source beats when both voices show evidence of the same period.
After the bass exchange it looks for a pitched answer in the next two
bars. The new guide can leave a gap for it at a phrase boundary and
return on a fresh attack. A guide that also carries the drums stays open.

With **Swap bass**, the planner can compare different handover beats
while keeping the source cues, style, loops and tempo plan. The low EQ
change takes 95 to 170 ms and finishes on the chosen beat. If the old bass
oscillator also plays drums, its upper frequencies can continue over the
new bass. A return can fill a rest or replace a matching pedal. The planner
can also try a two-, four- or eight-beat replacement over an active bass when the old loop
fits the other pitched voices and the incoming rhythm can restart. Both
bass faders and both low EQ curves switch together for the return.
The search tries different source bars and handover beats for this
exchange. Old percussion can fill gaps between new hits after the swap.
Each proposed return competes with the same cue, tempo and loop sources
without that return. On large tempo changes an outgoing percussion loop
can carry the rhythm for up to four more bars while the incoming pulse
settles. A shared bass and drum oscillator needs its low EQ closed.

Each style can change tempo before the overlap, after it, on both sides
of a shared tempo, or gradually through it. For compatible three-against-four
pulses the planner can try keeping either tune on its original grid. The
tempo limits on both tunes still apply.

**Make the mix** can audition up to eight arrangements when the project
allows at least twelve bars, or five for shorter settings. It compares
entry points, exits, overlap lengths, tempo curves and voice choices.
It can strip the mix down to drums and bass, isolate an arpeggio or
rebuild the accompaniment in stages after a four-beat break. A one-beat
stop needs a fresh downbeat and a gap or change in the incoming phrase.
The audio check distinguishes these planned breaks from an accidental
loss of bass and checks the energy of the following beat. While building
a set, the planner compares the previous two transitions for similar
breaks, bass timing, entry voices, overlap after the swap and contrast.
It also remembers pickup lengths and bass return timings across the set.
At a drop it can reopen the hook first and restore competing upper parts
on their next attacks. The audio score checks that the lift in the upper
frequencies lasts beyond the first transient.

Each stereo preview includes up to two bars on either side of the
overlap. The planner checks for a recognisable opening, a passage
shared by both tunes, an arrival and a clean handover. Short samples
of each oscillator in four frequency bands help set the level of quiet
replies under the new lead. The stereo check listens for low-end
gaps, closely spaced kick attacks, level jumps, repeated bars and clicks.
These checks are estimates. Playback uses the editable curves and loops
saved in the project. Without suitable source audio the planner uses the
measured rhythms and pitches alone.

The bar setting is a maximum. An uncertain grid or incompatible tempo limits
call for a free fade. A missing voice assignment, a hand-drawn voice envelope
or an occupied loop can also leave a pair with a regular transition. Explicit
pair settings take priority. Switching modes and applying **Blend all** again
removes the generated voice moves.

**Samples on lane 3** appear automatically in DJ Mix. The first tune gets
at least four bars to itself. The planner leaves room around transitions
and looks for a steady break or a less busy phrase. It borrows one voice
from another tune in the setlist, fits two to eight complete repetitions
inside the available space and marks the source with a loop cue. The
planner checks tonal samples against the local melody and bass when
beat measurements are available. A tune can stay on its own if no
suitable sample fits. The extra
clips do not add chapters or transitions.

Drums and arpeggios come in as extra layers. A borrowed bass usually
lowers the original bass for the duration of its envelope. Where a matching
voice was found, right-click the sample and choose **Layer over original**
or **Duck original** to change how the two play together. Mute the sample to
hear the untouched main part. You can also edit its loop, level and envelope.
Playback and export use the same settings.

Open **Options… → Sample library…**. Choose **Save voice…** to bookmark a
passage in one SID voice. Give it a name, category, rating or favourite star.
The library stores local references, so keep the SID files available.
Select a host tune, then compare **Solo**, **At BPM** and **In mix**. **At BPM**
plays the isolated voice at the playhead's current tempo. Choose the number
of passes and use **Insert at playhead** or drag the sample onto the timeline.
Listen to lane 3 and use Undo to reverse the insertion.

Give samples a collection and tags. Sort by BPM, key, rating or use count.
Select an entry for its waveform. **Projects…** shows uses in the open mix,
recent projects and variants. **Search folder…** includes more projects.
Use **Repair…** to find exact matches for missing or changed SID sources.
The content index remembers unchanged files between searches. Each proposed
replacement is verified before use. **Export…** packs the library and its SID
files into a 7z archive. **Import…** adds bookmarks from a package.

Enable **Include library in DJ Mix** to let automatic plans borrow saved samples.
Choose **Subtle**, **Balanced** or **Creative** and a minimum gap in seconds.
**Subtle** leaves a tune free after each insertion. **Balanced** allows up
to two independent samples on a long measured tune. **Creative** allows
up to four and can quote an earlier transition's exact bass loop when the
local notes fit. The sample editor and **Save voice…** offer loops of
½, ¾, 1, 1½ and 2 bars. Editing one sample reserves its space when
SidMixMe plans the others again.

**Update mix** and **Blend all** refresh automatic samples and keep edited
or locked ones. Applying **Glide** or **Median** removes untouched samples.
Hand-arranged clips remain in place. SidMixMe identifies sample clips
by their project links, so you can still put a full tune on the third lane.

With **Glide**, a set of 94, 120 and 120 BPM plays at those three base tempos. The first
transition gradually moves from 94 to 120. **Median** targets 120 BPM for all three.
Half and double time count as equivalent. The cyan BPM display follows the playhead,
including tempo curves. During an overlap it follows the tune with the highest voice gain.

**Options… → Tempo limit** restricts automatic changes to ±6%, ±10% or ±15% of each
tune's original tempo. **Unlimited** preserves the previous behaviour. At ±15%, 94 and
120 BPM can meet in time. At ±10%, their ranges have no common tempo, so the mix
uses a short free fade. The transition list shows where and why this happens.

Enable **Smart transitions** in **Options…** to let each pair choose its own
fade up to the selected bar count. Two similar tempos with plenty of room can
use **Long Mix**. A short tune or a key clash favours **Quick**. Other pairs
use **Smooth** or **DJ** with bass swap. Cues, the measured intro and the last
rhythmic bars help place the overlap. If the beat is missing or uncertain, or
the tempos are too far apart, the tunes keep their speeds during a short fade.
Check the reason under **Transitions**. Editing the beat grid by hand confirms
the timing for that tune. Individual transition edits always take priority.

To apply new settings to an existing timeline, use **Blend all**. This keeps speeds
set by hand. **Reset** (R) restores the selected tune's base speed and
realigns its transitions. **Reset bases** (Shift+R) does this for the
whole mix and returns the project to Glide. **Base tempo** sets a tune's speed, **End tempo** makes it gradually
speed up or slow down. Use **Tempo** (3) to draw a custom curve.

If the bars do not meet, place the playhead on the first beat of a bar, press **Bar starts
here**, then **Blend in**.

### Reuse an automation curve

To record a new curve, select an unlocked timeline tune and press
**Ctrl+Shift+R**. Choose volume, bass, mid, treble, filter, tempo or one
oscillator. Start at the playhead or use an intersecting project range.

* **Touch** writes while you move the slider or hold an arrow key.
* **Latch** holds the last value after release until you stop.
* **Write** replaces the whole interval. Set the initial value before
  pressing **Record**. Stopping early holds the last value through the end.

**Stop** ends the private monitor pass. Compare the original with the
recorded curve using **A · Original** and **B · Take**. Select a region to
record again or move several points together. The width and height controls
scale the selected points in time and value. Preview **Snap to beats** or
**Smooth** and use **Keep** to retain the edit in the draft before selecting
another region. **Apply** writes the curve in one undo step. Check the tempo
assistant before replacing an automatic glide.

Select a timeline tune and press **Ctrl+Shift+A** or right-click at the
desired start and choose **Automation patterns…**. Choose the closest beat
or the first available beat. A complete selection must fit before the end.
**Bass Kill** fades the bass over four bars, **Filter Build-up** opens a
filter over eight, **Breakdown** fades three voices in turn, **Stutter**
gates the volume and **Slow Down** draws a tempo ramp.

Try **Melody Only** to fade the backing voices, **Bass Drop** to cut and
restore the bass, or **Energy Rise** for volume, filter and tempo together.
**Drum Loop** repeats the first beat and ducks the accompaniment. **Echo
Break** repeats a fragment at decreasing volume. For **Voice Exchange**,
select the incoming tune and a passage entirely inside the overlap.
Use **Amount** to mix the curves with the existing automation. For a loop
it controls ducking or decay. Choose a chip or oscillator for voice edits.
Reopen the dialog to **Bypass** or **Enable** a pattern on this tune. If
later edits conflict, those changes are kept and the toggle is refused.

Choose a lane and **Copy** to capture your own shape over the chosen
number of beats. **All curves** combines lanes. Voice copies use the
chosen SID, or the first SID for **All chips**, and omit the residual
track. Name the copy and use **Save copy** to keep
it locally for other projects. Open another tune, select the clipboard
or a saved pattern, then change the length or tick **Reverse**. The tune's
beat grid, including timing anchors, sets the spacing. **Hear** loops a
private draft. **Paste** changes the project in one undo step. To use a
tempo pattern over an automatic glide, reset that glide first.

### Check the beat grid

Open **Beat & key → Grid…** on the timeline or right-click a setlist entry and choose
**Beat grid…**. The percentage describes how consistently the detected notes align
with the grid. Check the original tempo with **Loop** and **Metronome**. The stronger
click marks the start of each bar. The click goes only to the preview device.

Type a BPM, halve or double it, then use the 1 or 10 ms buttons to move the grid.
**Detected** restores the analysis. **Apply** updates the selected occurrence and
its linked setlist entry. Check **Remember** to reuse the correction for future
additions of this file content and song. Uncheck it and apply to forget the local
default. Existing projects retain the grids saved in them.

After detailed analysis, **Sections** shows how the pulse and SID voices
change over the recording. Pick a 12-second section to jump to it. Each row
shows the local tempo, confidence and estimated oscillator numbers for bass,
drums and lead. A question mark flags an uncertain beat. The metronome stays
on the editable grid so you can hear where it drifts.

Automatic transitions look for a steady passage near each trim or cue. They
can use a different tempo at the end of one tune and the beginning of the
next. A break without a reliable pulse calls for a free fade. A hand-set
grid takes priority. Automatic voice choices use the roles near the middle
of the overlap. You can still select a voice yourself.

Select a section to see an estimated **Intro**, **Main**, **Break** or
**Outro**, its confidence, energy and any repeating pattern. Repetitions
compare note timing, pitch and oscillator activity within the 12-second
windows. Drift is the signed time from the closest editable beat to the
detected local beat. Use the preview metronome to check it by ear.

Open **Beat grid → Hot cues & anchors…**. Enter a time in the original
recording, or choose a suggested 4-, 8- or 16-bar phrase. **Snap** uses
the current grid. **Hear** loops up to eight seconds with a metronome.
Choose **Mix In** or **Mix Out** for automatic entry and exit suggestions.
**Drop**, **Break**, **Loop** and **Jump** are personal landmarks. Use
**Auto** to keep the previous behaviour.

- Pick **A** to **H**, enter a name, choose a colour and press **Set cue**.
  Select a filled slot to recall it, or use **Clear** to remove it. In the
  timeline, Ctrl+Alt+1 through 8 jumps to the selected clip's corresponding
  cue. Automatic handovers consider these positions along with clip cues.
- At a downbeat where the pulse changes, enter the new BPM and press
  **Set downbeat**. Each anchor starts a fresh bar and stays in force
  until the next one. This corrects snapping, metronome and beat matching
  without altering the source recording. **Remove** deletes the selected
  anchor. **Detected** in Beat grid restores the automatic grid.

Choose **Use edits**, then **Apply** in Beat grid. Edits to hot cues become
local defaults for later additions of the same SID content and subtune.
**Remember** also saves the grid and anchors. Undo changes the project,
leaving the local defaults in place.

### Listen through the transitions

Use **Ctrl+T** to filter main handovers, samples or all events.
The host name connects a layer or a voice exchange with its tune.
**Gaps & silence** first shows gaps in the arrangement, including coverage
by other active tracks. **Check silence** measures the rendered signal
with effects and limiting, then shows passages quiet for at least one
second. **Go to** moves the playhead to the exact event.

The assistant compares local activity during the actual overlap when
section data is available. Strong bass lines, two busy lead voices, a
change in key, rhythmic fit, energy and drift can change the ranking and
suggest a **Melody Swap**. These estimates depend on what the SID driver
does with the oscillators. Compare the alternatives by ear.

Choose **Transitions → Guided check…**. Select **Warnings only** to focus on
trouble spots, or **Hide checked** to resume where you left off. Set the time
before and after each handover, then choose **Play through**. Playback advances
on its own. **Skip** moves on without marking a pair, **Mark checked** saves your
approval in the project and **Reopen** clears it. **Edit…** opens the transition
editor and the review shows the new rating when you return. Changes to
the sound of either tune, overlapping samples, echo tails or master gain
can reopen a check. Renaming a clip preserves approval. Ctrl+Z can undo
a confirmation.

### Edit one transition

The coloured bands flag possible beat drift, bass or lead overlap and
strong clashes. Click a band to hear the passage or use the list and **Loop**.
**Try fix…** lets you audition a bass or melody swap, shorten the fade or
move the incoming cue by a bar. Choose **Whole fade** to compare versions.

Choose **Compare…** in **Transitions** or **Guided check** to open the
transition assistant. The first row is the current timeline. The remaining
rows show available alternatives in order of fit. **Smooth** eases the handover,
**Quick** uses a short fade at original speed, **Bass Swap** hands over the low
frequencies and **Echo Out** lets the previous tune trail away. The scores
describe timing, key, level and overlap. Two styles can have the same score
and sound very different.

Search the command palette for **DJ transition assistant** to jump to a
nearby pair. Suitable tunes can also offer drum loops, a bass handover,
a double loop or a filter sweep. Check the voices, length, score and warnings.
**Lock after applying** protects the handover. Undo reverts both changes.

Choose **Loop** and switch rows to compare. Press A for the original or
B for the last alternative. A short crossfade preserves playback as the
position switches by beat, or by relative loop position without a grid.
With a grid you can switch automatically every 2, 4, 8, 16 or 32 bars. **Match level**
adjusts only the preview, using a short excerpt near the handover. The
same controls are available in the transition editor. **Apply** commits one edit.
**Find bridge…** is available for adjacent linked tunes in setlist order.

The sample, selective transition, automation, tempo and variant previews
also offer manual A/B, switches every 2, 4, 8 or 16 bars and **Match level**.
When either side lacks a beat grid, use manual comparison.
It opens the two-sided bridge search. A chosen bridge goes into the setlist
first. Restore project defaults on a custom handover before splitting the pair.

Open **Transitions** (Ctrl+T) and choose **Edit** beside a pair. The two waveforms share
a time scale. Press **Loop** and adjust **Length** (1–32 bars), **Crossfade**, **Tempo**
and **Bass swap** as you listen. A short tune or a tempo limit can shorten the fade.
Switch between **A · Original** and **B · Edited** to compare. **Apply** makes one
undoable edit. **Cancel** or Esc leaves the mix as it was.

The white markers show where the overlap starts in each tune. Drag **Mix-out** on
the upper waveform or **Mix-in** on the lower one. Choose **Beat**, **Bar** or **Free**
for snapping. Hold Shift while dragging to bypass the grid, or nudge a time by 1 ms
with the arrows beside its value in seconds. **Suggest** looks for a suitable cue
first, then uses the detected rhythm, intro and ending. **Reset points** returns
just these two times to automatic placement.

Under **SID voices**, try one of the following handovers during a fade. Use **Out**
and **In** to correct a suggested voice or choose the starting voice for a sequence.
Pitch, noise and note attacks give clues about the roles. A single oscillator may
play several parts, so check the result with **Loop**. The colours on each waveform
show the gain of the three voices on the selected chip.

| SID voices | What you hear |
|---|---|
| Bass First | The bass changes before the other voices. Turn off **Bass swap** for the full bass at the start. |
| Drums Only | The outgoing rhythm plays on its own before the new tune joins it. |
| Melody Swap | The leads switch in a short fade around the middle. |
| Voice by Voice | Three pairs of oscillators fade across one after another. |
| Breakdown | The old voices drop out in sequence, then the new voices enter in sequence. |
| Filter Sweep | A high-pass filter thins out the old tune while a low-pass filter opens on the new one. |

Choose **Whole tune** for a conventional fade. These are the built-in presets.

| Preset | What you hear |
|---|---|
| Smooth | An 8-bar equal-power crossfade |
| Quick | A 2-bar linear fade |
| DJ | 8 bars with matched beats and a bass swap in the middle |
| Long Mix | A 16-bar equal-power crossfade |
| Echo Out | A 4-bar fade with three quieter repeats of the outgoing tune |
| Classic C64 | One bar at the original speeds of both tunes |
| Hard Cut | A direct switch on the beat when a beat is known |

Type a name and choose **Save preset** to use your settings in other projects on this
computer. Presets include the voice choices. Mix-in and mix-out times stay with the
pair. The mix stores the settings themselves, so the transition travels with the
project. **Blend all** keeps individual choices. Choose **Project defaults** in the
editor and apply it to follow the mix settings again.

### Markers and time ranges

An absolute project marker stays at a fixed mix time. To follow a tune,
choose it when setting a marker. Its source position follows moves and
tempo changes. Trimming past the marker parks it at the nearest edge.
Removing the tune leaves the marker at its last mix time.

Shift-drag the time ruler in either direction to select a passage. Press **Ctrl+L**
to repeat it and **Space** to stop. Right-click the ruler or press **Ctrl+Shift+M**
to set both times numerically. Enter minutes and seconds such as `1:24.500` or
enter seconds alone. Choose **Clear range** and **Apply** to remove the selection.

In the same dialog, enter a name, choose a colour and use **Add**. Choose a marker
to **Update** its name, colour or time, **Go to** it or use its position as a range
boundary. **Apply** stores all changes in one undo step. Markers stay at absolute
mix times as you rearrange tunes. Clip cues travel with their tunes. Jump to the
previous or next marker with Ctrl+comma and Ctrl+period.

### Save and export

Open **Mix variants** with **Ctrl+Shift+V**. Name a version and choose
**Save current**, then save the project. Each variant keeps its own
arrangement, setlist, markers and options. A and B compare the current
mix with the saved one at the corresponding tune position when possible.
**Open** loads a working copy in one undo step. **Replace** updates the
named snapshot. Enter a new name and choose **Duplicate** or **Rename**.
The comparison lists tune, tempo, transition and duration differences.
**Use transition** applies the selected recipe to an editable pair in the
current mix. The tunes must still be neighbours in the same order.

Select several versions with Ctrl or Shift, choose WAV, FLAC or MP3 and
press **Queue export…**. Each export uses its own snapshot. Existing files
get a numbered alternative, and the working mix stays open. Project
packages include tunes used only in variants.

In **Variants**, select **Profile…** to store formats, tags, loudness,
track list, chapters and optional reports with the selected version.
The export folder is chosen for each batch. Review the paths, available
space and estimated duration before starting. The queue reserves sidecars
and interrupted jobs too. Restore a batch together after restarting.

Choose **Report (.json)** for a `.report.json` file with integrated
loudness, true peak after gain and before encoding, frame counts and file
checksums. Space estimates separate staged output and recovery audio.
Queued exports verify existing destinations again before replacement.
If the file changed or a previous job lacks a checksum, use **Retry as…**
in the queue (Ctrl+Shift+E) with an unused name and the original format.
**Manage cache…** can clear saved loudness reports. Startup removes orphan
recovery files in the private checkpoint directory.

Choose **Export…** (Ctrl+E), pick the main audio format and filename, then select
any extra formats. WAV, FLAC and MP3 share one pass through the stereo mix.
When a range exists, tick **Only selected range** to export that passage. The
export processes the earlier audio to preserve the sound of the EQ, filter and
limiter at the cut. Level checks and normalisation then use only the selected
passage. Separate tune files are available for full mixes.
Enable CUE or text chapters and choose **Use markers** to label chapters with
marker names instead of tune titles. Times count from the beginning of the
exported passage and the marker at its exact end is excluded.
Check the estimated size and free space, then optionally enter a title, artist,
album and four-digit year. You can also write these alongside the finished mix.

- A **CUE sheet** marks up to 99 tracks in the mix. If two tunes start in the same
  CUE frame, choose a timestamp list instead.
- A **timestamp list** (`.txt`) gives the start times and titles for chapters, for
  example in a YouTube description.
- **Separate files** put each edited tune in a numbered file in a folder named after
  the mix, such as `Evening tracks`. Cuts, effects and fades stay in place.

**Check mix…** reviews your project and measures the selected audio. **Export**
also checks the project before queueing. It lists missing or replaced SIDs,
unchecked transitions, speed changes above 12%, misplaced chapter markers,
pending setlist edits, differences from the target duration and file conflicts.
Choose a row and use **Go to** or the corresponding action to fix it.
**Check levels** adds audio measurements to a quick review. You can accept
deliberate choices for this export. Missing sources, conflicting destinations
and oversized WAV files must be resolved first. FLAC accepts longer mixes.

The audio check renders the final stereo signal including fades, effects and the
limiter. It reports integrated loudness in LUFS, an estimate of true peak from
4× oversampling in dBTP and maximum limiter reduction. Double-click a warning
to hear the passage in a loop. The check flags silence lasting at least one
second, abrupt level changes, true peaks above −1 dBTP and more than 3 dB of
limiting. A deliberate break can also appear on this list.
The stereo check marks potential cancellations and loss of bass when
folding to mono. It also checks for clicks and peaks on a single side.
Treat the warnings as listening suggestions, especially for wide stereo
effects or intentional breaks.

For a measured warning, open the diagnosis and choose a tune, layer or
SID voice. **This passage only** uses a separate gain envelope with short
ramps so existing automation stays intact. Clear it to adjust the entire
clip or voice. **Test selection** compares the original, a version without
the source and successively larger cuts from 0.5 to 24 dB. The search
checks the full warning and up to three seconds on each side. It stops
at the first safe cut that resolves the warning. Review partial improvements
by ear. For longer passages step through the listening windows. **Apply level**
makes one undoable edit. Locked sources and unsafe proposals stay protected.
For local corrections the mixer and meters can reuse the unchanged
start of the test window. The four most recent small reports within the
same inspection can be reused after verifying the sources and settings.

When rechecking after an edit, the master scan can resume from a verified
point before the change. It restores the mixer, limiter and meters together,
including any warning that began before the checkpoint. Up to 16 MiB of
session memory is reserved for these checkpoints.
Verified mixer and meter checkpoints also use up to 32 MiB on disk.
After a restart the scan can resume before an edit if the sources, settings
and signal history still match. Clear these under **Manage cache…**.

**Normalise to** accepts whole numbers from −35 to −8 LUFS. The export applies
a constant gain, limited to keep the true peak at or below −1 dBTP. This can
leave the mix quieter than the target. Each separate tune gets its own adjustment.
The measurements are taken before encoding. A lossy MP3 decoder can change peaks.

Repeated checks and normalised exports reuse matching level measurements during
the session. For an excerpt, SidMixMe can resume from a saved copy of the mixer,
including gain curves, echoes, filters and limiter history. It verifies source
contents first. A changed tune or setting invalidates the affected results.
The first pass may still process the earlier part of a long mix. Tunes starting
beyond the final audio block and limiter lookahead are skipped for that range.

**Export queue.** Export keeps a snapshot of the current arrangement. Choose
**Add export…** for another job, or close the queue and keep editing. Right-click
**Export…** or press Ctrl+Shift+E to reopen the queue. Select a job to review
progress, estimated time left and stage timings. **Pause** and **Resume** keep
the current export in memory. Rendering shared with playback may continue.
For a waiting job, **Up** and **Down** move it one place and **Run next**
puts it first in line. The current render keeps running. The queue remembers
the order across restarts. Remaining time uses recent completed exports
and current progress. Space checks account for pending outputs on each drive
and show when temporary recovery storage is limited.
**Retry** uses the original snapshot after a failed or cancelled export. Keep the
source files in place. Choose **Save queue and quit** to keep unfinished jobs.
On the next start, including after an interruption, choose **Restore** for one job
or **Restore all**. Closing the queue leaves interrupted jobs for later.
When space permits, the persistent queue saves a verified audio prefix and
mixer state about every 12 seconds of audio. WAV restores the prefix into a
fresh file. FLAC and MP3 re-encode that audio without synthesising it again.
Formats share one render. A changed input, incompatible engine or damaged
checkpoint can require a fresh render. Allow up to eight additional bytes
per stereo frame for recovery. Cancel, discard or finish to free this space.
The queue checks staged outputs and keeps checksums for published files.
Select **Verify** on a completed job to check it again. If a target has changed,
choose another filename. The queue remembers up to 50 completed jobs with their
active time, combined size and result. **Clear finished** removes finished entries
from the list and keeps the files.

The queue stores immutable snapshots separately from order, progress and
priority. Jobs can share unchanged project data. A damaged snapshot affects
only jobs that depend on it. Unused data is reclaimed when the queue is saved.
One open window at a time owns the queue file in the application data directory.
If another instance owns it or writing fails, the queue shows a warning and
**Save queue and quit** is unavailable.

Project saves and audio exports finish writing temporary files before replacing the
chosen destination. Additional formats, companion files and track folders never
overwrite existing ones. Choose another mix name if one already exists.

**Passing a mix on.** A `.sidmix` file is JSON. It names tunes of the HVSC by their path in the
collection, so it opens on any computer that has one; tunes from other folders are kept with
their full path. To send everything at once, choose *Project with its tunes, 7z* under
**Export…**: mix, playlist and tunes in one file, which **Open…** unpacks and opens again.
You can also export a setlist before building the timeline. Both project formats remember
the setlist order, length limit, tempo mode, transition length and bass swap. Older projects
without these settings use your local defaults. The tunes belong to their authors, so
mind whom you pass them to.

**Repairing a project.** Saved projects include a content fingerprint for
personal SIDs as well as HVSC tunes. On opening a project, SidMixMe checks
the files and searches your configured folders for missing or changed tunes.
You can run the check again under **Recent → Repair project…**. Identical
files can be linked automatically, even after renaming. When there are
unresolved entries, inspect the suggested paths, **Listen** and choose
**Use file** to accept a different version. The replacement needs to
contain all subtunes used by the project.

**Search folder…** checks an additional folder and its subfolders.
**Map folder…** changes the selected tune's old folder and keeps relative
paths underneath it. This also helps older projects without fingerprints.
**Choose SID…** lets you locate a file directly. Applying the repairs
updates all affected occurrences in the setlist and timeline in one undo
step. Save to keep those changes. The SID files themselves stay untouched.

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
| Ctrl+K | search commands and shortcuts |
| F6 | choose workspace, layout and mix preset |
| Ctrl+Shift+F5 to F10 | run a favourite command |
| Ctrl+Shift+T | inspect and edit tempo by section |
| Ctrl+F | find entries in the focused setlist or search the tune browser |
| Ctrl+Shift+B | browse, select and mix songs |
| Ctrl+Shift+R | record automation |
| Ctrl+Shift+V | save and compare mix variants |
| Ctrl+Left, Right | playhead by a beat, with Shift by a bar |
| Up, Down | choose a tune |
| Left, Right | move it by a beat, with Alt by 5 ms |
| Ctrl+Up, Down | move it to another lane |
| I, O, D | cut off its start, its end, or divide it at the playhead |
| L | loop four bars; after 4, Shift+Left and Right change its length, Alt+Up and Down the repeats |
| M, S; Alt+1 to 8 | mute and solo the tune; a voice, with Shift solo |
| X, P | blend in, hear the transition |
| Shift+P, Ctrl+T | repeat a transition, review or edit transitions |
| F2 | choose a subtune in search results, or edit length, loudness and pin position in the setlist |
| Ctrl+Shift+O | recent projects and recovery |
| Ctrl+I, Ctrl+M | add SID files to the setlist, make, update or rebuild the mix |
| R, Shift+R | reset base speed and realign transitions for one tune or all tunes |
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
- **Preview.** After a tempo change you can listen to a stretched preview.
  When the exact rendering is ready, playback blends it in at the same position
  over 8 ms. This also works while you loop the same range in a preview window.
  Export waits for the exact audio.
- **Audio output.** Click the audio status at the bottom right to follow the system
  default or choose a specific device. If it disconnects, reconnect it or choose
  another output. Playback resumes when an output is available. The panel counts
  underruns and restarts. If playback breaks up, try increasing **Buffer** from
  the default 100 ms. The available sizes range from 50 to 500 ms.
  Optional **Auto** buffer control works separately for the main and
  headphone outputs. After repeated underruns it increases the buffer
  by one step, then tries a smaller size after sustained stable playback.
  It remembers the size per device.
  Under **Playback events…**, use **Refresh** to see recent underruns per
  output. Select a row for the device, position, missing audio duration,
  queue depth before refill and concurrent work. **Go to** returns to a
  position in the unchanged timeline. Counts describe device playback,
  independent of the exported file. As either buffer drains, SidMixMe
  reduces render concurrency. At critical pressure background export and
  DJ processing pause between blocks. New analysis steps wait for the buffer
  to recover. Work resumes gradually. Manual buffer settings stay in effect.
- **Headphones.** In the same panel, choose a second output under
  **Headphones** and set its volume. Start the mix, then **Listen** to a
  browser song, compare transitions or audition a bridge. The mix keeps
  playing on its own output. The browser's **Stop** ends private playback.
  Headphone volume has no effect on exports. If the device goes missing
  or matches the main output, the preview stops. Choose distinct devices
  and start the preview again. **Use main output** returns to the
  single-device behaviour where a preview interrupts playback.
- **Analysis.** SidMixMe saves results locally and reuses them across sessions.
  It identifies a tune by file contents and song number. Detailed measurements also
  take duration and chip settings into account. They include beat confidence, key,
  tuning, loudness, peak level and the end of the music.
- **Render profile.** Open the rendering status panel. **Balanced** reserves
  processor time for the editor and playback. **Eco** uses up to two render
  workers. **Performance** favours throughput. **Live** uses a single worker
  during playback. When the audio buffer runs low the shared pool can slow
  background work. Profiles do not change the export quality.
- **Register recordings.** Compressed SID writes share the disk budget with
  rendered tracks. A matching file, song, duration, ROM set and emulator can
  reuse the recording after a restart, even for a different tempo or pitch.
- **Audio and cache.** The audio status panel shows each tune's rendering progress,
  any errors and the cache limit (1–50 GiB, default 20 GiB). The counts cover distinct
  renderings, including originals and tempo or pitch changes. Files in use may temporarily
  exceed the limit. The cache lives in `SidMixMe/cache` below the local application data.
  **Manage cache…** shows usage by type. Clear unused tracks, register
  recordings, analysis, loudness reports, mixer checkpoints or DJ audition scores separately.
  DJ scores take up to 3 MiB on disk. The hit rate and estimated time saved
  refer to this session. Savings add up the original rendering times for
  reused scores. Concurrent rendering can reduce wall-clock savings. A whole-frame
  move of a pair can reuse the same rating. A change to its source, mix
  curves, relative timing, render engine or scoring version invalidates it.
  Personal grids, collections and queued recovery files are protected.
  Missing or corrupt entries are rebuilt when needed.
  The variable `SIDMIXME_DIR` moves that folder. Zooming out on a long mix uses
  lower-resolution peaks for the visible waveforms. Newly rendered tracks
  store multiple zoom levels. Visible peaks can load while the workers verify
  the underlying audio. Playback requires verified audio. The previous cache
  format still works and rebuilds peaks from samples when opened.
  Render workers prioritise the current and next tunes and auditions, then
  look ahead 30 seconds. On longer timelines the renderer uses a time index
  to find the clips and echoes audible in each block.
  Export rechecks the source files before rendering, even if the date and size match.
- **Rights.** The music belongs to its composers. Ask them before you publish a mix.

## How it works

1. **Record.** SidPlayFpNet runs the C64 program
   once, without sound, and every write to the SID registers is noted with its clock cycle.
2. **Change.** Tempo and pitch are changed in that recording, each without the other. The
   tempo only stretches the idle time between two calls of the play routine, as if the C64
   called it more slowly.
3. **Render.** The selected SID engine plays the recording
   once for each voice. The voices that are not heard keep running, so sync and ring
   modulation survive. A further track per chip holds the rest: samples played through the
   volume register, and what the voices do to each other in the filter. All tracks
   together are exactly the original.
4. **Mix.** Volume, equaliser and filter work on the voices in floating point. A limiter
   that hears peaks coming keeps the sum below full scale.

The standard preview uses the full player, including FM. A custom sound
uses the recorded writes as they arrive, with up to three SID chips.
To reproduce the first samples of SidMixMe 0.5.6, a standard preview starts
with the preceding 6581 filter range and capacitor setting during warm-up.
It returns to the defaults for playback. The chips in each render are independent.

## Building

Use the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
The two managed SID packages, their source and the pinned version are in
[third-party/SidPlayFpNet](third-party/SidPlayFpNet). The SID checks need
no native bridge, audio device, HVSC or ROMs.

```bash
dotnet run --project tests/SidMixMe.Checks -c Release -- --sid
```

For playback through an audio device, build the miniaudio bridge once.
Rebuild it if upgrading from 0.5.6. ABI 5 contains only device functions.
MP3 export also needs LAME.

```bash
# Windows in MSYS2 UCRT64, with mingw-w64-ucrt-x86_64-lame for MP3
./scripts/build-native-msys2.sh

# Linux and macOS. Skip the first step if LAME is installed.
./scripts/build-lame-unix.sh
./scripts/build-native-unix.sh

# All platforms
dotnet run --project src/SidMixMe.Gui -c Release
```

The following checks use synthetic tunes unless a collection or tunes are supplied.

```bash
dotnet run --project tests/SidMixMe.Checks -c Release -- --review artifacts/review/local  # one build for the full review
dotnet run --project tests/SidMixMe.Checks -c Release -- --mix               # mixer, effects, export
dotnet run --project tests/SidMixMe.Checks -c Release -- --dj                # DJ planning and sample editing
dotnet run --project tests/SidMixMe.Checks -c Release -- --benchmark         # fixed synthetic analysis and WAV export
dotnet run --project tests/SidMixMe.Checks -c Release -- --index-benchmark   # 10k, 50k and 100k synthetic songs
dotnet run --project tests/SidMixMe.Checks -c Release -- --wave-benchmark    # 10, 50, 100 and 250 four-second clips
dotnet run --project tests/SidMixMe.Checks -c Release -- --startup-benchmark 10000  # also 50000 or 100000
dotnet run --project tests/SidMixMe.Checks -c Release -- --setlist <folder>  # setlist and transitions without a sound device
dotnet run --project tests/SidMixMe.Checks -c Release -- --gui <folder>      # the window, with pictures
dotnet run --project tests/SidMixMe.Checks -c Release -- --set <folder> <tunes>  # a whole mix of real tunes, with times
dotnet run --project tests/SidMixMe.Checks -c Release -- <HVSC> [ROMs] [tune]  # write replay against the full C64 player
```

For a repeatable comparison with 0.5.9, run each version's own
`--benchmark` in a separate checkout. Use the same native libraries, .NET
runtime and machine for both runs. Run `--benchmark` on an idle system
several times. It reports wall time and process CPU time in milliseconds,
managed allocations and peak working set in bytes, and the SHA-256 of
decoded PCM samples. Analysis covers 120 seconds of synthetic pulses
after recording. Export includes two overlapping sources, a tempo change,
EQ and a volume curve. Each invocation starts with a fresh profile.

Use the optional **Audio and library comparison** in a manual CI run
to time 0.5.17, 0.5.18 and the chosen revision on the same Linux runner.
The six runs per revision rotate their order. The job compares decoded
PCM and analysis fields, then checks startup and indexing at 10,000,
50,000 and 100,000 entries. The standalone benchmark also reports
register recording, arrangement, emulation, interpolation and effect
timings separately from the end-to-end export.
Use `--analysis-benchmark` to compare fresh emulation with verified PCM reuse,
`--setlist-benchmark` to time full analysis and playback readiness together,
`--range-benchmark` for the final five minutes of a one-hour DJ mix after restart, and
`--browser-benchmark` for 100,000 synthetic candidates with concurrent
library updates and device-free audio rendering.
The separate index benchmark times opening and filtering a generated
index, excluding application startup, source validation and audio analysis.
It also compares cold and repeat searches across 100,000 generated SID files.
The startup benchmark measures Avalonia initialisation through the first
headless frame and first page of 400 results with a synthetic HVSC path
list. It excludes process launch, fixture creation and actual SID reads.

For a release review, `--review <folder>` runs `core`, `mix`, `setlist` and
`gui` in order. Append the names to run just those checks, for example
`--review artifacts/review/local core mix setlist` without an audio device.
They share one private build. Each has a separate process and temporary
profile. The first failure stops the review and returns its exit code.
Screenshots go into `setlist` and `gui` under the requested folder.

Each project run builds the checks, GUI and core in a fresh temporary folder.
The launcher removes that build, the settings, audio cache and test files when
the run ends, including after a build or test failure. A persistent file lock
causes a failure with the path to the folder. The small launcher and its
metadata stay in `bin/launcher` and `obj/launcher` under `tests/SidMixMe.Checks`.
The next run rebuilds the checks. Screenshots and requested exports stay in the output folder.
For instance, `--mix <folder>` keeps the FLAC samples for inspection.

An explicit `dotnet build SidMixMe.slnx` creates a reusable build. Running
its checks DLL cleans the test data and leaves the build available to other
consumers. To avoid leaving these builds among reports, restore and build
reject an `--artifacts-path` inside `artifacts/review` unless you explicitly
pass `-p:KeepReviewBuild=true`. The CI and package jobs remove their shared
build after the last check. Neither mode sweeps other builds or the native
libraries.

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

## Related projects

- [SidMe](https://github.com/mburgst/SidMe) — Listen to the Commodore 64.
- [SidPlayFpNet](https://github.com/mburgst/SidPlayFpNet) — Emulate the SID in C#.
