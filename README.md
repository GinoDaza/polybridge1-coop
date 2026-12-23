# Poly Bridge Coop

A BepInEx mod that adds two-player co-op to **Poly Bridge 1** (Unity 5.5, Mono, x86).
Each player runs their own game; the mod links them over TCP (LAN or a virtual LAN such as Radmin VPN).

## How it plays

- Every level has two bridges: the host's and the guest's.
- You see one bridge at a time and can edit whichever one you are looking at. Press **F2** to switch.
- Edits sync live, piece by piece (~4 times a second), so both players can build on the same bridge at once.
  If both change the *same* piece at the same moment, both games settle on one of the two versions.
- A small box at the top right shows which bridge you are editing and where your partner is.
  The full panel hides itself when you connect; F1 brings it back.
- Your partner's cursor shows on the bridge you are both looking at. **F3** pings a spot,
  with a sound and an arrow at the screen edge if it is out of view. Each player picks their color in the panel.
- **F1** opens the panel: host, join, "go to partner's level", copy the other bridge here.
- Physics is never synced: each game simulates the bridge locally.

## Setup

1. Both players unzip `PolyBridgeCoop.zip` into their Poly Bridge folder, next to `polybridge.exe`
   (see Development to build it).
2. If you are not on the same LAN, both join the same Radmin VPN network.
3. Host: F1 → *Host a game*. Allow `polybridge.exe` through Windows Firewall (TCP 7777) if asked.
4. Guest: F1 → enter the host's IP (26.x.x.x on Radmin VPN) → *Join that host*.

Settings (name, port, keys) live in `BepInEx/config/polybridge.coop.cfg`.
To see the log live in a console window, set `Enabled = true` under `[Logging.Console]` in `BepInEx/config/BepInEx.cfg`.

## Development (WSL / Linux)

Requires the .NET SDK (`dotnet-sdk-10.0`). The game's DLLs are not in the repo: copy them to `lib/`:

```
lib/Assembly-CSharp.dll, lib/UnityEngine.dll, lib/UnityEngine.UI.dll   # from polybridge_Data/Managed
lib/BepInEx.dll, lib/0Harmony.dll                                      # from BepInEx/core
```

- `tools/build-package.sh` builds the mod and writes `dist/PolyBridgeCoop.zip` (BepInEx + mod), ready to share.
- `tools/install.sh` builds and installs into `POLYBRIDGE_DIR` (default: Steam's standard folder on `C:`, as seen from WSL).
- `dotnet run --project tests/NetSelfTest` tests the network layer and the sync ordering without the game.
- Log: `<game>/BepInEx/LogOutput.log`.

## Layout

- `src/PolyBridgeCoop/Game/GameAdapter.cs`: every call into the game's code (save/load bridge, undo, level identity).
- `src/PolyBridgeCoop/Coop/`: sync logic (`CoopController`), the per-piece merge (`BridgeStore`) and the save format (`BridgeScene`).
- `src/PolyBridgeCoop/Net/`: framed TCP peer and message encoding.
- `src/PolyBridgeCoop/UI/`: IMGUI panel and status box (`CoopOverlay`), partner cursor, pings.

## Known limits

- Your partner's edits appear when you are not holding a mouse button or drawing a piece, and clear your current selection.
- Both players need the same mod version.
- "Go to partner's level" works for campaign levels; for Workshop and Sandbox, open the same level by hand.
- Co-editing the sandbox *level* itself (terrain, vehicles) is not synced yet.
- Loading a bridge from the partner keeps your undo history, but the swap itself is not an undo step.
