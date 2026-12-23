# MDDFoundation

Shared foundation utilities used by MDD projects.

This package is currently intended for internal or small-audience use and should be treated as alpha-quality API surface.

## Version

The manually maintained source version is `<Version>` in `MDDFoundation.csproj`. Bump at least the third (patch) number with every
change to this project. The loaded version (with its build time) is written on every line of the
file-copy log below.

## File-copy log

Optional and off by default. A copy opts in by setting `FileCopyProgress.LogCopy = true` (with an
optional `LogNote`); `FileCopyLog.Enabled = true` logs every copy in the process.
`CopyToAsyncSequentialReadChunked` and `CopyToAsyncWindowsNative` then append one line per completed,
failed or cancelled transfer to `FileCopy_log.txt` in the application's log directory: time, outcome,
file, size, rate, elapsed, source, destinations, engine version and parameters, per-stage timings
(read/hash/write), error, note, and the application and MDDFoundation versions. The file rotates at
5 MB and one rotated file is kept. Calling `FileCopyLog.Write` directly always records, so other copy
routines can log into the same file.
