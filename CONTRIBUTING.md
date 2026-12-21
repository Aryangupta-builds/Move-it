# Contributing

Thanks for helping. Small, focused pull requests are easiest to review.

## Ground rules
- This is a public repository: never commit secrets, keystores, certificates, real device names, e-mail addresses, hostnames or private logs.
  Use synthetic values (`203.0.113.5`, `relay.example.com`, `example.com`, "Demo PC").
- Do not weaken the chat security rules (remote access off by default, time-boxed, allowlist, sealed vault) and do not change the wire protocol without discussing it first.
- The direct build keeps every feature. Anything a Microsoft Store app may not do (administrator actions, installing or downloading programs, registry writes) must be behind `StoreEdition` (`src/App/StoreEdition.cs`).
- No new dependencies and no renaming of the product without an issue first.

## Before you open a pull request
```bash
python -m unittest discover -s tools -p "test_*.py"
node tools/relay/relay-selftest.js
```
On Windows also run `MoveIt.exe --selftest` and `--smoketest`; for Android `gradle testFullDebugUnitTest testStoreDebugUnitTest`.

## Commits
One logical change per commit, in the form `feat(store): ...`, `fix(ci): ...`, `docs: ...`. Add a line to `CHANGELOG.md` for anything a person using Move It would notice.
