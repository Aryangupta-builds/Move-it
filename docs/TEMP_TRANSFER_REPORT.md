# TEMPORARY: detailed transfer report (delete after tuning)

Every transfer (laptop send, laptop receive, send to the Android app) writes one very detailed text report when it ends, so that an AI can read it and find what to change to make transfers faster.

Where: `Documents\MoveIt-TEMP-Transfer-Diagnostics\TEMP-transfer-<send|receive>-<date>-<time>.txt`
Also `index.csv` in the same folder: one line per transfer, to compare runs before and after a change.

Run it on BOTH laptops (the sender and the receiver each write their own report), then give the two .txt files (and index.csv) to the AI.

What is inside: verdict and ideal time, machine and link facts, where the time went (disk / network / CPU / memory / per-file overhead), every file with its size, mode, time and speed, size classes, the engine's decisions every 5 s, the speed second by second, TCP round trip and resend facts, stalls, events (dead streams, retry rounds), a list of findings with estimated seconds saved, and a JSON summary.

Nothing is measured twice: it only reads numbers the transfer already has. A failure inside it is swallowed, it can never stop a transfer. It was not compiled or run on Windows in the authoring sandbox.

## Remove it completely
1. Delete `src/Transfer/TransferTelemetry.cs`.
2. Delete every line that contains `tel` / `TEMP` in `src/Transfer/Adaptive.cs` (class AdaptiveSession: field `tel`, `Setup`, `Sample`, `Decision`, `Finish`, `FileBegin`, `Note`, and the `tel?.FileDone()` part of `FileDone`).
3. Delete the lines marked `// TEMP diagnostics` in `Transfer.cs`, `PhoneSend.cs` and `ParallelChunks.cs` (`ati.FileBegin(...)`, `ati.Note(...)`; in ParallelChunks restore `catch (Exception)`).
4. Delete this file and the CHANGELOG entry.
Or only set `TransferTelemetry.Enabled = false`: nothing is measured or written.
