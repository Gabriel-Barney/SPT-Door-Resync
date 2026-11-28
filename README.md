# Fika Door Resync

A BepInEx plugin for **SPT 4.1.6 and Fika Core 2.4.6**. When an ordinary door stays open for one player and shut for another, the plugin uses the raid host’s state to correct the client. It supports player-hosted and Fika headless raids.

## Install

1. Download **DoorResync-0.4.2.zip** from the [0.4.2 release](https://github.com/Gabriel-Barney/SPT-Door-Dsync/releases/tag/v0.4.2).
2. Close the game and headless client. Extract the ZIP into each player’s SPT installation and, if used, the separate headless installation.
3. Verify that each installation contains `BepInEx/plugins/DoorResync/DoorResync.dll`. A backend-only SPT server requires no plugin.

To uninstall, close the game and remove that DLL from each installation.

## Which doors qualify

The plugin registers ordinary networked doors that the game marks as operable and available for interaction. It skips static scenery, disabled interactions and broken doors. A door that starts locked needs a key, breach or skill indicator to qualify. Script-controlled doors that start locked without any of those indicators are skipped for that raid.

The host checks for reports on a three-second cycle. Clients correct an open/shut mismatch after two consecutive reports agree on the host state and the client still sees the same discrepancy. The plugin leaves unlocking and breaching to the game. State-change events invalidate cached reports. A staggered fallback scan catches silent changes about every 48 seconds per batch.

## Build on Windows

Install PowerShell 7 and the .NET SDK. Supply the path to your own SPT installation with Fika installed. The build uses its local game and plugin assemblies as references.

```powershell
./Build.ps1 -SptRoot 'D:/Games/SPT'
```

The script writes the DLL under `build/BepInEx/plugins/DoorResync/` and a ready-to-install ZIP in the repository root.

## Verify

```powershell
pwsh -NoProfile -File ./Benchmark.ps1
```

The standalone benchmark checks the registration filter, changing-door reports and recovery from a silent state change. It times 10,000 report-preparation sweeps across 512 simulated stable doors. It runs without game files. Live raid frame times and network behavior require an in-game test.
