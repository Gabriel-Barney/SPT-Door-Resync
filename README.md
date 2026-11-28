# Fika Door Resync

> **AI development disclosure**
> OpenAI Codex helped write the plugin, its benchmark, and this documentation.

A BepInEx plugin for **SPT 4.1.6 and Fika Core 2.4.6**. When an ordinary door stays open for one player and shut for another, the plugin uses the raid host’s state to correct the client. It supports player-hosted and Fika headless raids.

## Install

Start with a working SPT 4.1.6 and Fika Core 2.4.6 setup. Everyone should use the same [DoorResync-0.4.2.zip](https://github.com/Gabriel-Barney/SPT-Door-Dsync/releases/download/v0.4.2/DoorResync-0.4.2.zip). The ZIP already contains the `BepInEx` folder. Extract it at the top level of each game installation so it merges with the existing `BepInEx` folder. A machine running only the SPT backend requires no plugin.

### Player-hosted Fika raids

1. The player hosting the raid and every player joining it should close their game.
2. On each player's PC, extract the ZIP into the SPT folder containing `EscapeFromTarkov.exe`. For example, if the host plays from `D:\Games\SPT`, the installed file should be `D:\Games\SPT\BepInEx\plugins\DoorResync\DoorResync.dll`.
3. Check that same relative DLL path on each joining player's PC. Start Fika normally, then host or join the raid.

### Fika headless raids

**Install Door Resync on both the headless raid host and every player's game client.** The headless host sends door states, and each player's plugin applies corrections locally. A separate machine running only the SPT backend needs no installation.

1. Close all participating game clients. On the machine running the headless host, stop the headless client and its Fika Headless Manager.
2. Extract the ZIP into the **headless SPT installation** containing `FikaHeadlessManager.exe`. Check for `BepInEx\plugins\DoorResync\DoorResync.dll` under that folder.
3. Extract the same ZIP into **each player's regular SPT installation**, including the player who requests the raid. If one PC runs both a player and a headless client, install the ZIP in both game folders.
4. Start your Fika setup normally, start the headless manager, then select **Use Headless Host** when hosting the raid.

### Verify or remove the plugin

After startup, open `BepInEx\LogOutput.log` in each participating installation and search for `Fika Door Resync` in the BepInEx loading messages. For a headless raid, check the headless installation's log as well as the player logs.

To uninstall, close the affected clients and remove `BepInEx\plugins\DoorResync\DoorResync.dll` from each installation.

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
