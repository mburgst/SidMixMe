# SidMixMe checks

Use the test launcher for local checks. Run a release review from the
repository root with this command.

```sh
dotnet run --project tests/SidMixMe.Checks -c Release -- --review artifacts/review/local
```

This builds once and removes the private build on exit. Append a selection
such as `core mix setlist` for a machine without audio. Use a distinct report
folder for each set of screenshots you want to keep. For individual checks
see the commands in README.md.

Direct solution builds and direct DLL runs have a different lifetime. If a
test needs its own custom build, create a unique temporary directory for
`--artifacts-path` and remove it in a `finally` block or an exit trap after
the last consumer. Keep reports and exports outside that directory. Clean
up only the temporary directory owned by the current run.
