# AGENTS.md

BepInEx mod adding two-player co-op to Poly Bridge 1 (Unity 5.5, Mono, x86, .NET 3.5). See README.md.

## Rules

- Everything in this repo is written in English: code, identifiers, comments, docs, commit messages and logs.
- Target `net35`: no async/await, Tasks, ValueTuple or concurrent collections.
- All calls into the game's code go through `src/PolyBridgeCoop/Game/GameAdapter.cs`.
- Never use the game's `Singleton<T>.Instance` for objects that may not exist: it creates an empty one.
- Never commit the game's DLLs or decompiled code (`lib/` and `decompiled/` are gitignored for that).

## Commands

- Build and install into the game: `tools/install.sh` (set `POLYBRIDGE_DIR` if the game is not in Steam's default folder)
- Build the zip to share: `tools/build-package.sh` (writes `dist/PolyBridgeCoop.zip`)
- Test: `dotnet run --project tests/NetSelfTest`
