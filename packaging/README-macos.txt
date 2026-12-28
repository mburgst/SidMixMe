SidMixMe @VERSION@ for macOS

Unpack and move SidMixMe.app into your Applications folder. The app is not notarised
by Apple, so macOS refuses it the first time. Allow it in System Settings, Privacy &
Security, "Open Anyway", or in the Terminal:

    xattr -dr com.apple.quarantine /Applications/SidMixMe.app

Getting started
  Use "Add SID files..." to build a setlist, or choose "Folders..." to browse
  your HVSC and personal folders. Double-click a tune to add it to the setlist.
  Drag to reorder, choose Glide or Median, then press "Make the mix".
  Space plays the mix. R resets one tune's tempo. Shift+R resets all.
  Save a .sidmix or choose "Export..." to pack the project and tunes as 7z.

C64 ROMs
  A few tunes need the ROMs of the C64. They are not included and must not be passed
  on. If you have them, put them here:
    ~/Library/Application Support/SidMixMe/roms
      kernal-901227-03.bin   basic-901226-01.bin   chargen-901225-01.bin

Where things are kept
  Click the audio status at the bottom right to change the cache limit.
  The default is 20 GiB. Active files may temporarily exceed the limit.
  Rendered tunes are stored in
    ~/Library/Application Support/SidMixMe/cache

Licence
  GPL-2.0-or-later. The texts and the source (source.zip) are inside the app, in
  Contents/Resources: right-click the app, "Show Package Contents".
