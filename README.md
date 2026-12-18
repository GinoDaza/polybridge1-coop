# Poly Bridge Coop

A BepInEx mod that adds two-player co-op to **Poly Bridge 1** (Unity 5.5, Mono, x86).
Each player runs their own game; the mod links them over TCP (LAN or a virtual LAN such as Radmin VPN).

## How it plays

- Every level has two bridges: the host's and the guest's.
- You see one bridge at a time and can edit whichever one you are looking at. Press **F2** to switch.
- Edits sync live (whole bridge, ~4 times a second). If both players edit the same bridge at the same
  moment, both games settle on the same result (versioned, deterministic tie-break).
- Your partner's cursor shows on the bridge you are both looking at. **F3** pings a spot,
  with a sound and an arrow at the screen edge if it is out of view. Each player picks their color in the panel.
- **F1** opens the panel: host, join, "go to partner's level", copy the other bridge here.
- Physics is never synced: each game simulates the bridge locally.

## Setup

1. Both players install the package (below) into their Poly Bridge folder.
2. If you are not on the same LAN, both join the same Radmin VPN network.
3. Host: F1 → *Host a game*. Allow `polybridge.exe` through Windows Firewall (TCP 7777) if asked.
4. Guest: F1 → enter the host's IP (26.x.x.x on Radmin VPN) → *Join that host*.

Settings (name, port, keys) live in `BepInEx/config/polybridge.coop.cfg`.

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
- `src/PolyBridgeCoop/Coop/`: sync logic (`CoopController`) and the versioned bridge store (`BridgeStore`).
- `src/PolyBridgeCoop/Net/`: framed TCP peer and message encoding.
- `src/PolyBridgeCoop/UI/CoopOverlay.cs`: IMGUI panel, status line, partner cursor, pings.

## Known limits (v0.1)

- Whole-bridge sync: fine on LAN, but a very large bridge edited by both at once means one edit wins.
- "Go to partner's level" works for campaign levels; for Workshop and Sandbox, open the same level by hand.
- Co-editing the sandbox *level* itself (terrain, vehicles) is not synced yet.
- Loading a bridge from the partner keeps your undo history, but the swap itself is not an undo step.
