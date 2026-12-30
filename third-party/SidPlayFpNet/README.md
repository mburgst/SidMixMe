# SidPlayFpNet

This directory is a local NuGet source for the two managed SID packages.
The packages and source archive come from [SidPlayFpNet 0.1.0-alpha.10](https://github.com/mburgst/SidPlayFpNet/releases/tag/v0.1.0-alpha.10).
See [NOTICE.md](NOTICE.md) for the upstream versions and attribution.
The release archive includes this directory in the SidMixMe source.

To update the dependency, replace both packages and the matching source zip
together. Verify the three SHA-256 digests against the upstream release,
refresh the licence files and the three lines in `SHA256SUMS`, then update
`SidPlayFpNetVersion` in `Directory.Build.props`. Run the SID and mix checks.
The PCM hashes in `ManagedSidChecks.cs` were measured with the original
SidMixMe 0.5.6 Windows x64 bridge. Investigate differences against that
reference before accepting any new hashes.
