# Changelog

## 0.5.19

- See both tunes' allowed BPM ranges and compare a free, staged or short fade. Audition a bridge when no shared tempo fits.
- Compare two setlist positions by ear, including both handovers, keys, tempo, fit and duration.
- Step through competing voices in the bar ratings and compare individual corrections during playback.
- Blind-test up to four measured takes in the full mix. Match listening levels and reveal the favourite.
- Play through measured warnings, remember deliberate pauses and jumps and review corrections in context.
- Protect both playback devices by pausing background work during critical buffer shortages and resuming in stages.
- Prepare only the voices, effects and ducking sources still needed for a verified DJ comparison.
- Resume interrupted DJ comparisons from saved mixer checkpoints after reopening a project.
- Reuse the unchanged audio and meter history when testing local cuts. Keep the smallest safe half-decibel step.
- Rate neighbouring handovers together to give the middle tune room for its bass, melody and tempo changes.

## 0.5.18

- See both neighbouring transition scores and the estimated duration while moving setlist entries. Preview the best slot and hear both handovers.
- Keep a start, end or handover fixed when changing tempo. Preview gaps and overlaps and optionally move later tunes and their linked samples.
- Keep a bass exchange, looped voice or incoming part when regenerating a DJ handover.
- Find measured audio warnings in the navigator. Seek or loop a passage and see when a new measurement is needed.
- Limit a gain correction to one passage with short ramps while keeping existing automation.
- Review each DJ bar for competing voices and changes in activity. Soften individual clashes and compare by ear.
- Hear the entry while the full mix is checked. Switch to each measured take as it becomes available.
- Resume master measurements from compatible mixer and meter checkpoints across restarts.
- Test smaller level changes first, in half-decibel steps. Check the warning and nearby audio for side effects.
- Track buffer shortages separately for speakers and headphones. Slow down rendering and encoding as the playback buffer drains.

## 0.5.17

- Review main handovers and samples together or separately. Jump to uncovered gaps and measure silence in the rendered mix.
- Re-evaluate edited DJ handovers against the generated take without losing manual changes.
- Hear lead entries, alternating replies, loop pickups and bass changes on a beat ruler. Isolate the voices behind an event.
- Move tempo points as a group, draw ramps and compare a private curve with the current one before applying it.
- Compare setlist order and choose which occurrence settings to merge. Preview duration and transition fit.
- Compare up to three drafts and the current handover in the full mix. Share source preparation and matching mixer history.
- Investigate measured warnings with a source muted or attenuated. Apply an improvement as one reversible level change.
- Resume master measurements before the first affected clip and reopen approvals when the surrounding layers or effects change.
- Reuse the DJ score file across requests, track recent scores in constant time and show hit rates and estimated savings.
- Render visible rows of the tempo overview on demand and share timeline geometry between painting and hit testing.

The automatic DJ planner also considers distinctive incoming phrases, alternating voices, bass returns and compatible three-against-four rhythms.

## 0.5.16

- Compare up to three DJ arrangements, with cues, timing, strengths and trade-offs. Stereo auditions now consider up to five candidates across the full overlap.
- Drag bass changes and voice loops on a beat grid. Adjust lengths, mute preview voices and reset individual parts.
- Follow tempo across the whole tune. Restore base speed, clear glides or protect original speed. Set separate limits for groups of setlist entries.
- Compare two setlists by SID content and subtune, review differences and combine their entries without losing intended repeats.
- Preview several saved handovers together, resolve conflicts and apply them to the Studio draft in one undo step.
- Check the chosen DJ transition with the surrounding mix, including extra layers, ducking, effects and limiting.
- Compare mono and stereo during preview. Locate potential cancellations, weak bass and one-sided clicks or peaks.
- Reuse DJ audition scores after reopening a project or moving both decks by the same number of audio frames.
- Reuse timeline order and playback end times when resetting tempo. Cancel large operations without applying partial changes.
- Optionally adapt buffers to playback conditions for each output device. Improve playback scheduling on Windows and refill the queue after startup.

## 0.5.15

- Compare DJ styles for one handover with a graph, A/B listening, regeneration and a pair lock.
- Inspect entry, main and exit BPM, edit a point, restore a section and limit automatic speed changes independently in each direction.
- Save Studio drafts locally, resume or recover work, redo decisions and transfer individual transitions between drafts.
- Manage multiple setlists per project. Copy or move selections, exchange JSON, M3U8 and CSV, select search matches and remove verified repeats with confirmation.
- Switch between Guided and Expert, choose mix presets, save layouts and assign shortcuts to favourite commands.
- Plan DJ styles across the set with Classic, Club or Creative profiles, measured energy, sample spacing and protected handovers.
- Update only affected playback groups after DJ control edits. Share source checks during preparation and compare incremental playback against a full rebuild.
- Share identical DJ audio evaluations and reuse completed scores within a bounded cache.
- Isolate unavailable audio by SID and subtune, keep scoring other handovers and retry from the editor.
- Compare target-duration suggestions with adaptive search, timing and phrase priorities, and optional peak and cool-down times.

## 0.5.14

- Plan transitions, DJ samples and target time in one Studio draft. Undo individual decisions there and apply the result in a single edit.
- Switch the navigator to DJ view to select a deck or sample, see voice and bass changes, and locate conflicts with protected passages.
- Find a specific setlist entry by name, subtune, BPM, key or status. Detect copies of the same SID subtune even under different filenames.
- Compare the same occurrence, time or transition by ear. Review changes and additions, or hide the identities for a blind choice.
- Organise voice samples with collections, tags, waveforms, usage and sorting. Repair sources and exchange libraries as 7z packages.
- Search for combinations of compatible trims, repeats and handovers in the background to approach the requested duration.
- Share analysis and original audio work across identical requests. Give playback priority and measure time to a playable setlist.
- Store compact undo steps for faders, switches and automation curves. Keep structural changes and recovery compatible with existing projects.
- Reuse an on-disk SID content index across searches and repairs. Verify a replacement against the expected source before accepting it.
- Store queued projects and variants separately from queue order and progress. Isolate damaged jobs on restart and reclaim unused data.

## 0.5.13

- Compare DJ handovers, see which SID voices are involved and lock the chosen transition in the same edit.
- Draw, move, resize and audition Must Play ranges on the timeline. Gold marks protected notes and red indicates a conflict.
- Save individual SID voice samples locally, rate them, audition them in the mix and drag them to the third lane.
- Adjust a planned duration with individual trims, crossfades and phrase repeats. See the time change before applying.
- Compare edits by ear with timed A/B switching and optional level matching across the editors.
- Reuse verified PCM for full analysis and add missing DJ phrase measurements to compatible analysis records.
- Reuse unchanged transitions in the background when selecting individual edits. Cancel obsolete previews.
- Reuse verified mixer checkpoints for range exports with DJ layers, ducking, voice replacements and loops.
- Rank samples by rhythm, pitch and role. Control repetition, spacing and intensity.
- Check disk space across queued exports, estimate time left and reorder waiting jobs with persistent priorities.

## 0.5.12

- Choose individual automatic transitions, audition changes, protect a pair or start with warnings only.
- Mark several Must Play ranges per setlist tune. Original time stays stable through speed changes.
- Follow colour-coded voice roles and confidence on the timeline and save corrections per subtune.
- Compare alternatives for a single DJ sample, change the voice and loop, then replace it in place.
- Save export formats, tags, cue sheets and levels with each variant. Review paths, disk space and estimated time before starting.
- Measure SID analysis stages, share equivalent mono and single-voice work and yield to playback.
- Restore mixer state before preparing a range export and render just the required sources when possible.
- Update filtered and sorted library results in batches and keep the selected song in view during analysis.
- Persist and restore a whole export batch together. Reserve filenames across queued and interrupted work.
- Compare variants by occurrence, relative order, automation, effects, voice settings and DJ samples.

## 0.5.11

- Follow original, current and target BPM on the timeline. Double-click the tempo to restore the original speed.
- Start a Quick Mix with Ctrl+Alt+M. Refine the draft with the fully analysed setlist and keep manual edits.
- Compare automation takes before applying them. Punch into a selected interval, move or scale groups of points and preview smoothing and beat snapping.
- Inspect SID voice roles by section, override uncertain assignments and follow bass, drums, arpeggios or melody with solo, mute and automatic voice fades.
- Duplicate, rename and compare variants. Reuse an individual transition or export several versions without changing the open mix.
- Reduce register processing, resampling, analysis and stereo effect work. The optional CI comparison measures the same synthetic sources across three versions.
- Seek large automation curves by binary search and advance through them with a cursor. Test 10,000 points with seeks and loops.
- Start reading settings during launch, cancel obsolete searches and reuse sorted pages. Reopen the last browser page and selected song.
- Reuse audio and loudness results across name, colour and path changes when source content and audible settings match.
- Persist mixer state for range exports, including filters, echo and limiting. Missing or damaged entries fall back to a fresh render.

## 0.5.10

- Select several browser results or an entire filtered playlist with Ctrl+Shift+B. Sort, shuffle, limit, rate, tag, add to a crate or build a mix.
- Click the coloured strip in the transition editor to hear possible beat, bass or melody clashes and try a local correction.
- Record volume, EQ, filter, tempo or an oscillator in Touch, Latch or Write mode with Ctrl+Shift+R. Apply a take as one undoable curve.
- Keep named mix variants in one project. Compare them at the playhead with A and B, open a working copy or export it.
- Press Ctrl+K to find a command, see why it is unavailable or star it for later.
- Schedule A/B switches in the audio engine at 2, 4, 8, 16 or 32 bars. The display follows the audio leaving the device buffer.
- Refine loop boundaries together by up to 5 ms using stereo and individual voice samples. Pick a seam fade or a hard cut.
- Read cached waveform levels for visible clips while background workers verify the audio. Older cache files still play.
- Keep personal song details in a separate SQLite library. Back up, merge and reconnect files by content and subtune.
- Verify queued destinations, retry to a new name, reuse loudness measurements between sessions and optionally export a JSON report.

## 0.5.9

- Switch between transition drafts with A and B while the loop keeps playing. Match preview levels or alternate every eight bars.
- Select several timeline tunes with the Move tool, move or lock them together, duplicate the selection or close a gap up to the next lock.
- Press Shift+L for ranked loop suggestions from two to 32 bars. Audition the seam before applying a loop.
- Open Collections with Ctrl+Shift+F. Organise individual songs into crates, add ratings, tags and notes, or save a live filter as a smart playlist.
- Try Melody Only, Bass Drop, Drum Loop, Voice Exchange, Echo Break and Energy Rise. Adjust the amount, route voices per chip, save combined curves and bypass individual edits.
- See a provisional tempo after the first 30 seconds of recording. The same SID player continues through grid refinement and detailed analysis.
- Search a compact index and load detailed results on demand. A scan can check several songs from one SID together.
- Reuse unaffected transitions during setlist planning and duration trials. Changes to shared settings or protected pairs trigger fresh calculations when necessary.
- Inspect and clear individual caches without losing personal beat grids or queue recovery. Stored analysis accounts for emulator and ROM changes.
- Restore queued WAV renders from checkpoints and reuse verified PCM for FLAC and MP3. Verify finished audio against saved checksums.

## 0.5.8

- Choose a Warm-up, Party, Festival, Wave or custom energy goal for Best order. Check the planned curve against the overview.
- Open the tempo assistant for original, base, current and target BPM, automatic and manual changes, individual limits and original tempo protection.
- Compare replacements on both sides of a setlist entry or linked timeline tune. Audition the original and the alternative and undo the exchange in one step.
- Copy, save, reverse, stretch and preview beat-based automation with Ctrl+Shift+A. Five built-in patterns include Bass Kill, Filter Build-up, Breakdown, Stutter and Slow Down.
- Assign a role to each hot cue and attach project markers to a tune so they follow edits.
- See the beat grid and key in the setlist while detailed measurements continue in the background.
- Compare the passages that actually overlap. Local bass, melody, rhythm, key, energy and drift inform transition suggestions.
- Measure loudness in small PCM blocks and retain the filter state between them.
- Choose Eco, Balanced, Performance or Live for the shared rendering pool. Playback and preview can reduce background work.
- Reuse compressed SID register recordings across sessions within the audio cache limit. Recordings and rendered tracks account for the emulator and ROMs.

## 0.5.7 (2026-12-30)

- SidPlayFpNet now runs the C64, records SID writes and renders voices and previews in .NET 10. Building from source needs a fresh audio device bridge for ABI 5.
- Use **Transitions → Compare…** to audition Smooth, Quick, Bass Swap and Echo Out against the current handover or look for a bridge.
- Switch the overview between the arrangement, tempo, loudness and SID activity. Seek or pan in any view.
- Select several setlist entries with Ctrl or Shift. Move, duplicate, pin or remove a block, set play times and choose loudness matching in a single edit.
- Name up to eight hot cues per SID and subtune, reuse them across projects and jump to them with Ctrl+Alt+1–8.
- Route private auditions to a second output with its own volume while the main mix continues.
- Inspect estimated musical sections and beat drift, correct timing locally with several anchors and use phrase boundaries for transitions.
- See bridge suggestions as they are rated, include analysed subtunes, prefer favourites on ties and filter repeated tunes.
- Open **Edit history** with Ctrl+H to jump between named steps. Checkpoints and compressed changes reduce memory use.
- Repeat a range export from a matching mixer checkpoint. Reuse unchanged loudness measurements and check the WAV size limit up front.
- Review sources, transitions, tempo, duration, markers, audio warnings and destination conflicts before export. Jump to the affected passage or accept intentional choices.

## 0.5.6 (2026-12-30)

- Press F3 in the setlist to find a tune that bridges two neighbours. Compare both ratings and audition both transitions before inserting it.
- Click or drag the overview strip below the timeline to navigate the whole mix. See the playhead, warnings, markers and the visible area.
- Use **Guided check** to play through all transitions or just the warnings. Set the lead-in and tail, check, skip or edit each pair.
- Setlist symbols identify new, changed, moved and protected tunes. Double-click a linked entry to reveal it. Audio export warns about pending changes.
- Add named colour markers and select a range on the ruler. Loop or export that section and optionally use marker names as chapters.
- Inspect local beat confidence, tempo and SID voice roles in different sections of a tune. Smart transitions can use stable sections near the handover.
- Preview loops can switch to the exact rendering in place. Playback and upcoming material receive priority.
- The mixer indexes clip and echo intervals to reduce work for long sets.
- **Recent → Repair project…** identifies moved and changed SID files, including those from personal folders. Review replacements and fix multiple links in one edit.
- The export queue remembers history and unfinished tasks. Restore interrupted jobs, check destinations and skip completed formats.

## 0.5.5 (2026-12-29)

- Drag Mix-in and Mix-out on the transition waveforms. Snap to beats or bars, shift by milliseconds or ask for suggested points.
- Check the beat grid with a preview-only metronome. See the confidence of the detected beat, halve or double BPM, adjust the grid and remember corrections per SID and song.
- Shape the handover with **Bass First**, **Drums Only**, **Melody Swap**, **Voice by Voice**, **Breakdown** or **Filter Sweep**. Voice suggestions can be changed by hand.
- Plan a set to a target duration. The estimate includes tempo, trims and overlaps. Explicit limits, protected tunes and manual edits can prevent an exact fit.
- Compare and audition orders, updates and rebuilds before applying them in one undo step. The first automatic mix still takes a single click.
- **Smart transitions** chooses a preset for each pair. A less certain beat or a tempo limit can favour a short free fade.
- Analyse a folder or the collection in the background. Pause and resume scanning, limit its CPU budget, page through hits and analyse more results on demand.
- Setlist ordering and duration estimates run in the background. Timeline drawing uses cached render information and waveform peaks at several resolutions.
- Check the completed mix for loudness, true peak, limiting, level changes and silence. Audition flagged passages or normalise the export.
- Queue exports, pause or retry them, and write several formats from the same rendering. Follow progress, free space and processing times in the export queue.

## 0.5.4 (2026-12-29)

- Open **Transitions** (Ctrl+T) and choose **Edit** to see both waveforms. Change the length, fade, beat matching and bass swap while the transition loops. Compare A and B, then apply the edit in one undo step or discard it.
- Try **Smooth**, **Quick**, **DJ**, **Long Mix**, **Echo Out**, **Classic C64** or **Hard Cut**. Save your own presets locally. Individual transition settings stay with the mix.
- The setlist rates each incoming transition with a coloured dot. Hover for an explanation. Compare the total source time with the estimated mix time, including trims, tempo changes and overlaps.
- **Update mix** keeps manual edits when the setlist changes. **Rebuild all** starts over. Right-click a timeline tune to lock it or the transition into it.
- Star favourites, find recently heard tunes and filter by composer, BPM and key. BPM and key filters scan up to 200 unanalysed matches per search. Choose a subtune with F2 in the browser. A check mark identifies files already in the project.
- **Best order** considers the tempo limit, available overlap, key and loudness. It tries to separate repeats while keeping the first tune and pinned positions in place.
- **Match loudness** balances perceived levels when building a mix. Exclude individual entries with F2 in the setlist. Manual gain and volume curves stay separate.
- Analysis results persist across sessions. SidMixMe recognises the same file contents and song, and reuses measurements including tempo, beat confidence, key, loudness, peak level and the end of the music.
- Choose an audio output and buffer size in **Audio and cache**. The player retries a disconnected output and reports underruns and restarts.
- Project saves and audio exports replace the destination only after writing finishes. Check the estimated size, add tags and optionally export a CUE sheet, a chapter list for YouTube or separate files for each edited tune.

## 0.5.3 (2026-12-29)

- Review every transition with Ctrl+T. Warnings explain missing beats, gaps, timing problems and tempo limits. Shift+P repeats the selected transition with four seconds of context on each side.
- Limit automatic changes to ±6%, ±10% or ±15%. When the tempos cannot meet, SidMixMe uses a short free fade. Existing projects default to unlimited changes.
- Set a play-time limit for an individual setlist entry and pin positions for Best order. Use the … button or F2.
- Rendering prioritises the current and next tunes, previews and the visible timeline. Obsolete jobs and recordings are released while playback and export retain their audio. A new status panel shows errors, progress and an adjustable disk cache limit.
- Unsaved projects keep five rotating autosaves. After an interruption SidMixMe offers to recover a copy. Recent lists the last ten projects.
- Import and export 7z projects in the background with progress and cancellation. The editor keeps changes made while packing or unpacking.

## 0.5.2 (2026-12-28)

- SidMixMe now opens within the desktop work area on a 1024 × 768 display. The toolbar uses two rows in narrow windows. The browser, setlist and tune editor stay side by side.
- Select a tune to switch between **Mix**, **Effects**, **Beat & key** and **Voices** in the compact editor. Wider windows show all four sections together.
- The timeline adjusts the height of its lanes to show two three-voice tunes together. V and Shift+V scroll the selected voice into view.
- Help, folder selection and chip settings scroll when space is limited. The sound dialog keeps playback and confirmation buttons in view.

## 0.5.1 (2026-12-28)

This is the first public release with the setlist and automatic mixing. Double-click tunes to collect them, choose **Best order** if you like, then press **Make the mix** (Ctrl+M).

**Upgrading from 0.4.x or earlier?** Keep a copy of your older projects. SidMixMe 0.5.1 opens them, but earlier 0.4.x versions cannot read the new project format.

- The start screen opens SID files, folders and the five examples. Ctrl+I adds several SID files to the setlist as one undoable edit.
- The timeline shows the current BPM and total length. Choose Glide or Median beside Blend all. R resets one tune, Shift+R resets all and returns the project to Glide.
- The overview lets you jump to any tune and preview its transition. The editor fits windows down to 1080 × 600.
- Both project formats remember the mix settings. A setlist can travel in a 7z package before a mix exists.
- Making a mix keeps the natural end of the last tune and respects the selected cut. Cancelling or changing projects while it runs leaves the current timeline intact.
- Faster setlist ordering, searches across folders and HVSC, playback planning and audio previews. Offset clips keep a steady preview level. Export waits for the exact rendering and damaged cache entries can be replaced.
- The editor accepts beat grids from 20 to 600 BPM. Projects with values outside this range report the affected tune.

## 0.5.0 (2026-12-28)

- A setlist beside the search. Tunes are collected and put in order there first; *Best order* sorts them by tempo and key. Single tunes can still be dragged straight into the timeline
- *Make the mix* turns the setlist into a finished mix with one click, or Ctrl+M. *Options…* sets how long each tune plays, the tempo and the transitions
- The first tune no longer sets the tempo of all others. Every tune keeps its own, and it glides from one to the next where they meet, in step all the while. On request all run at the median of their tempos. *Own tempo after* is gone, as this is now the rule
- *Reset* beside the tempo, or R, gives a tune its original tempo back; for all of them right-click the empty timeline. Transitions stay in step
- *… at the end* lets a tune get steadily faster or slower
- An empty timeline explains the way to a first mix. The folder of the HVSC is chosen under *Folders…* now
- Mixes saved by this version cannot be opened by older ones; the other way round they can

## 0.4.0 (2026-12-28)

- Mixes keep tunes of the HVSC by their path within the collection, so they open wherever it lies, on any computer. A tune that a newer HVSC has moved is found by its MD5. Tunes from folders of your own are kept with their full path as before, and older mixes still open
- *Export…* also packs a project: one 7z file with the mix, a playlist to read and the tunes. *Open…*, or dropping it on the window, unpacks it into a folder beside it and opens the mix, with or without an HVSC
- Five example mixes come along, without the music: right-click the empty timeline. They need the HVSC

## 0.3.1 (2026-12-27)

- Single voices by key too: after 2 (volume) or 4 (loop) V goes from voice to voice. Alt+Up and Down then bend that voice's curve, and L loops it
- Loops by key: Shift+Left and Right make one a beat shorter or longer, Alt+Up and Down repeat it once more or less, Alt+Del removes it
- The window no longer stands still when the first tune is added, also while other programs keep the computer busy

## 0.3.0 (2026-12-27)

Better sound, more colour, and everything by key as well as by mouse.

- *Chip sound* for every tune: all settings of libresidfp, 6581 or 8580, and SIDLite, the small emulation in libsidplayfp, as a second engine. Try them out on the playing tune, then take them over for one tune, for the whole mix or for all new ones
- Full treble up to 19.5 kHz; before, the mixer took a little away from about 14 kHz on
- A limiter that turns loud passages down instead of bending them
- WAV and FLAC with 24 bits; MP3 is made without rounding to 16 bits first
- libsidplayfp 3.3.0 and libresidfp 1.3.1
- New colours: every tune and every kind of curve has its own
- The whole timeline by key: choose, move, trim, divide and loop tunes, mute voices, bend curves. F1 shows all keys
- A menu on right-click, trimming and dividing at the playhead, the view scrolls along while dragging, Esc gives up a drag
- Fixed: the beat that was found lay up to 55 ms beside the notes in many tunes, and a SID opens the notes of some up to 35 ms late, which is now measured too. Blended tunes did not quite fall together before. In a mix saved before, take such a tune out and add it again, or set its beat with B
- Fixed: the view jumped back to the playhead while you looked elsewhere; clips snapped to where the playhead had been; Del in the list of tunes removed one from the mix; Down did not go from the search into the list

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
