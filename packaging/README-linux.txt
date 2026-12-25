SidMixMe @VERSION@ for Linux

Unpack the folder and start ./SidMixMe. It brings its own .NET and needs a desktop
with X11 or XWayland, ALSA or PulseAudio, and the ICU library (libicu), all of which a
usual desktop system has.

Getting started
  Choose the folder of the High Voltage SID Collection with "HVSC...", or a folder of
  your own with "Folders", and drag tunes onto the timeline.

C64 ROMs
  A few tunes need the ROMs of the C64. They are not included and must not be passed
  on. If you have them, put them here:
    ~/.config/SidMixMe/roms
      kernal-901227-03.bin   basic-901226-01.bin   chargen-901225-01.bin

Where things are kept
  Rendered tunes are kept so that they load at once, 20 GB at most, in
    ~/.local/share/SidMixMe/cache

Licence
  GPL-2.0-or-later. See LICENSE.txt and THIRD-PARTY.txt; the source is in source.zip.
