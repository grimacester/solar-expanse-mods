# Test copies: try mods without risking your real game

Two small scripts and one plugin that let you

- keep a **second copy of Solar Expanse** with its own mods, saves and settings,
- run **two or more copies at the same time**, for example with and without your mod, or on two versions of the game,
- let a copy **play a save by itself** and check that tooltips and planet windows still open.

Your real game folder is only read, never changed.

## You need

- Solar Expanse on Steam, and Steam running (offline mode is fine)
- about 4 GB of disk space per copy
- memory: a big late-game save takes 4 to 8 GB per copy, less with low graphics

## 1. Make a copy

[Download the ZIP](https://github.com/grimacester/solar-expanse-mods/archive/refs/heads/main.zip), unpack it and open the folder `TestCopies`. Click into the address bar of that Explorer window, type `powershell`, press Enter, and run:

```powershell
powershell -ExecutionPolicy Bypass -File make-test-copy.ps1 -To "D:\SolarTest\A" -Letters TA -Save "My save"
```

- `-To` is a new folder outside your real game.
- `-Letters` are any two letters. They become the end of the copy's name, so `TA` keeps its saves in `Solar ExpanTA`.
- `-Save` brings along one of your saves. Leave it out to start empty.
- `-NoMods` starts without plugins. Otherwise your installed mods come along.

Run it again with another folder and other letters for a second copy.

## 2. Change the mods

Each copy has its own `BepInEx\plugins` and `BepInEx\config`. Put the version you want to test in one copy and leave the other as it was.

**Never copy `ModsData.json` from your real game into a copy.** It lists the full paths of your real mod folders. The script leaves it out, and the game writes a new one.

## 3. Start them

Double-click `Solar Expanse.exe` in the copy's folder, or start several at once in windows:

```powershell
powershell -ExecutionPolicy Bypass -File start-copies.ps1 -Copies "D:\SolarTest\A","D:\SolarTest\B"
```

## 4. Let them play by themselves (optional)

Put `TestDriver\TestDriver.dll` into `BepInEx\plugins\TestDriver\` in each copy. Then:

```powershell
powershell -ExecutionPolicy Bypass -File start-copies.ps1 -Copies "D:\SolarTest\A","D:\SolarTest\B" -Save "My save" -Minutes 30 -Lean -MinFreeRam 1.5
```

Each copy loads the save, opens the tooltip of every building and the window of every planet you own, plays at top speed, checks again, saves and closes.

- `-Lean` uses the lowest graphics. In our tests that cut memory from about 7 to 4.5 GB, at the same game speed.
- `-MinFreeRam` ends the run early, with its last save, before the PC runs out of memory.

Then look in each copy's `BepInEx\LogOutput.log`:

| Look for | Meaning |
|---|---|
| `DRIVER done` | it played to the end |
| `DRIVER FAILED` | a tooltip or window broke, with the error |
| `[Error` | errors from any mod |

Compare the two logs: a line that only one copy has comes from what you changed. The saves `DRIVER-START` and `DRIVER-END` show what happened in the game.

The plugin refuses to run in your real game.

## How it works

The game builds the path of its save folder and settings from its own name, which is stored in `Solar Expanse_Data\globalgamemanagers`. The script changes the last two letters of that name in the copy. The length stays the same, so the file stays valid. `steam_appid.txt` lets the copy start from its own folder; without it, Steam would start your real game instead.

## Good to know

- Copies don't update through Steam. After a game update, make new ones.
- Achievements or Steam Cloud in a copy are untested, so don't play your real campaign there.
- Don't share a copy. Only these scripts are free to pass on, the game isn't.
- To remove a copy, delete its folder, its save folder in `%USERPROFILE%\AppData\LocalLow\SpaceOps\` and its registry key in `HKEY_CURRENT_USER\Software\SpaceOps\`.

Made for game version 0.26.12.2.15. MIT license, like the rest of this repository.
