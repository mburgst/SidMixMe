SidMixMe @VERSION@ for Linux

Unpack the folder and start ./SidMixMe. It brings its own .NET and needs a desktop
with X11 or XWayland, ALSA or PulseAudio, and the ICU library (libicu), all of which a
usual desktop system has.

Getting started
  Use "Add SID files..." to build a setlist, or choose "Folders..." to browse
  your HVSC and personal folders. Double-click a tune to add it to the setlist.
  Drag to reorder, choose Glide or Median, then press "Make the mix".
  Space plays the mix. R resets one tune's tempo. Shift+R resets all.
  Save a .sidmix or choose "Export..." to pack the project and tunes as 7z.

C64 ROMs
  A few tunes need the ROMs of the C64. They are not included and must not be passed
  on. If you have them, put them here:
    ~/.config/SidMixMe/roms
      kernal-901227-03.bin   basic-901226-01.bin   chargen-901225-01.bin

Where things are kept
  Click the audio status at the bottom right to change the cache limit.
  The default is 20 GiB. Active files may temporarily exceed the limit.
  Rendered tunes are stored in
    ~/.local/share/SidMixMe/cache

Licence
  GPL-2.0-or-later. See LICENSE.txt and THIRD-PARTY.txt; the source is in source.zip.
