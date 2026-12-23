# Poly Bridge Coop

Two-player co-op mod for **Poly Bridge 1**. Build on the same bridge at the same time, over LAN or a VPN.

- Live sync, piece by piece
- Two bridges per level, one per player: view and edit either one
- Partner cursor and pings

## Install

Both players need the same version of the mod.

1. Download `PolyBridgeCoop.zip` from [Releases](https://github.com/GinoDaza/polybridge1-coop/releases/latest).
2. Unzip it into the game folder, next to `polybridge.exe`.

## Play

1. Not on the same LAN? Join the same VPN first (e.g. Radmin VPN).
2. Host: press **F1** → *Host a game*. Allow TCP port 7777 in the firewall if asked.
3. Guest: press **F1** → enter the host's IP → *Join that host*.

| Key | Action |
|---|---|
| F1 | Coop panel |
| F2 | Switch bridge |
| F3 | Ping |

Settings: `BepInEx/config/polybridge.coop.cfg`.

## Limitations

- Workshop and Sandbox levels must be opened by hand on both sides.
- Sandbox terrain and vehicles are not synced.

## Build from source

Only needed to change the mod. Requires the .NET 10 SDK and Bash (WSL or Linux). Copy these DLLs to `lib/`:

- From `polybridge_Data/Managed`: `Assembly-CSharp`, `UnityEngine`, `UnityEngine.UI`
- From BepInEx 5 x86 (`BepInEx/core`): `BepInEx`, `0Harmony`

```
tools/build-package.sh                  # writes dist/PolyBridgeCoop.zip
dotnet run --project tests/NetSelfTest  # tests
```

## License

[MIT](LICENSE). The release zip also includes BepInEx and its dependencies, under [their own licenses](package/BepInEx/plugins/PolyBridgeCoop/THIRD-PARTY-LICENSES.txt).
