# Solar Expanse bug-fix mods

Small, independent BepInEx 5 plugins that fix bugs in the base game of Solar Expanse. Each one does one thing, changes nothing else, and can be removed by deleting its folder.

Tested on the December 2026 Steam build of the game.

| Mod | What it fixes |
|---|---|
| **Route Save Fix** | Mass-driver (catapult) routes all share one ship ID, so on save every one of them was stored with the first one's name, count, pause and progress. Each route now saves its own state. |
| **Station ID Fix** | After a station is scrapped, the next station built at that body can get the ID of a station that still exists. Two stations then share one ID and their routes break on load. New stations now get a free ID, and the save-time renumbering never creates a clash. |
| **Station Removal Redirect** | Scrapping a station deletes its routes, but ships already flying there arrive at nothing and are lost with their cargo. Now routes, ships in flight and docked ships are moved to the orbit of the body the station circled. Ships already stranded by an earlier scrap are rescued when a save is loaded. |
| **Station Solar Fix** | Every save load added another copy of each station's hidden built-in solar panel. That stops, and existing extra copies are removed (both can be switched off in the config). |
| **Transmitter Fix** | Remote power transmitter percentages were shares of whatever spare power the body had, and the body always counted the transmitter's full rating as used. Now each target gets its percentage of the transmitter's capacity, and the body counts only what is actually being sent. |
| **Cyclic Fail Reason** | "Cyclical mission could not be created" now says which route and leg failed and why, for example *needs 1200 fuel, tanks hold 800* or *no fuel at the start, and none can be bought*. |

## Install

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (x64, Mono) into the game folder, if you don't already have it.
2. Download the zip from [Releases](../../releases).
3. Copy each mod folder you want into `Solar Expanse\BepInEx\plugins\`, so you end up with, for example, `BepInEx\plugins\RouteSaveFix\RouteSaveFix.dll`.
4. Start the game. Each mod writes one "active" line to `BepInEx\LogOutput.log`.

To remove a mod, delete its folder. None of them changes your save format.

## Building

1. Get a modern C# compiler: download the [Microsoft.Net.Compilers.Toolset](https://www.nuget.org/packages/Microsoft.Net.Compilers.Toolset) package (it is a zip) and unpack it to `tools\roslyn\` in this folder.
2. Run `.\build.ps1` (add `-Game "<path to Solar Expanse>"` if the game isn't in the default Steam folder).
3. The DLLs appear in `out\`.

The build references the game's own DLLs from your install. None of them are included here.

## Reporting problems

Open an [issue](../../issues) with your `BepInEx\LogOutput.log` attached and what you were doing.

## License

MIT, see [LICENSE](LICENSE).
