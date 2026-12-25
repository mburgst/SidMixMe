SidMixMe @VERSION@ for macOS

Unpack and move SidMixMe.app into your Applications folder. The app is not notarised
by Apple, so macOS refuses it the first time. Allow it in System Settings, Privacy &
Security, "Open Anyway", or in the Terminal:

    xattr -dr com.apple.quarantine /Applications/SidMixMe.app

Getting started
  Choose the folder of the High Voltage SID Collection with "HVSC...", or a folder of
  your own with "Folders", and drag tunes onto the timeline.

C64 ROMs
  A few tunes need the ROMs of the C64. They are not included and must not be passed
  on. If you have them, put them here:
    ~/Library/Application Support/SidMixMe/roms
      kernal-901227-03.bin   basic-901226-01.bin   chargen-901225-01.bin

Where things are kept
  Rendered tunes are kept so that they load at once, 20 GB at most, in
    ~/Library/Application Support/SidMixMe/cache

Licence
  GPL-2.0-or-later. The texts and the source (source.zip) are inside the app, in
  Contents/Resources: right-click the app, "Show Package Contents".
