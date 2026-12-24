# Solar Expanse mods

Small, independent BepInEx 5 plugins for Solar Expanse: bug fixes for the base game, and quality-of-life features. Each one does one thing and can be removed by deleting its folder. Pick only the ones you want.

**Game version:** made and tested on Solar Expanse **0.26.12.2.15** (Steam build 27091798, updated 2026-12-03). This version is the reference point for what each mod was written against. If a later game update breaks one, report it as an issue; if the game adds the same fix or feature itself, remove that mod.

Settings, where a mod has any, are in `BepInEx\config\com.grimacester.solarexpanse.<mod>.cfg` after the first start.

## Bug fixes

On the Steam Workshop as one item: [Bug Fixes](https://steamcommunity.com/sharedfiles/filedetails/?id=3852159482).

| Mod | What it fixes |
|---|---|
| **Route Save Fix** | Mass-driver (catapult) routes all share one ship ID, so on save every one of them was stored with the first one's name, count, pause and progress. Each route now saves its own state. |
| **Station ID Fix** | After a station is scrapped, the next station built at that body can get the ID of a station that still exists. Two stations then share one ID and their routes break on load. New stations now get a free ID, and the save-time renumbering never creates a clash. |
| **Station Removal Redirect** | Scrapping a station deletes its routes, but ships already flying there arrive at nothing and are lost with their cargo. Now routes, ships in flight and docked ships are moved to the orbit of the body the station circled. Ships already stranded by an earlier scrap are rescued when a save is loaded. |
| **Station Solar Fix** | Every save load added another copy of each station's hidden built-in solar panel. That stops, and existing extra copies are removed (both can be switched off in the config). |
| **Transmitter Fix** | Remote power transmitter percentages were shares of whatever spare power the body had, and the body always counted the transmitter's full rating as used. Now each target gets its percentage of the transmitter's capacity, and the body counts only what is actually being sent. |
| **Cyclic Fail Reason** | "Cyclical mission could not be created" now says which route and leg failed and why, for example *needs 1200 fuel, tanks hold 800* or *no fuel at the start, and none can be bought*. For a fuel-storage failure it also says how much propellant the leg wants and how much the start holds. |
| **Cyclic Fastest Fix** | Cyclic routes set to Fastest flew fast only on the leg planned by hand: every background leg fell back to the slow minimum-energy path (Earth to Titan orbit took 6 years on a fusion ship). Background legs now use the ship's real delta-v, limited to the propellant the start holds. Also: tankless solar sails on near-zero legs no longer fail the fuel check; two routes leaving one body on the same day no longer fly one of them empty on a years-long path; a leg loads the propellant in storage when that covers the burn; Wait-for-cargo routes sharing a body's stock load in order of who waited longest (capped hold time); a background leg whose chart cell has no transfer tries the next workable one; a route never takes the last 10 t (configurable) of a resource at its pickup body. It also switches a surface-to-orbit route to the launcher that is there when its own launch building was removed or replaced (the base game waits forever and says nothing), with a notification; cfg `[LostLauncher] SwitchLauncher`. |
| **Fleet Launch Fix** | A ship that once flew as an extra fleet member is left switched off by the game, so a mission it later leads launches and never departs. It is switched back on. Idle fleet members of a cyclic route are no longer offered for other missions (they stay editable in their route's window). A fleet landing no longer drags along ships that have since left the fleet, a route lead stranded at neither end of its route is put back at its start, and routes whose ships sit away from both ends are no longer silently deleted on load. |
| **Delta-V Guard** | A hop between two things in the same orbit (e.g. a planet's orbit to a station in it) could show a delta-v of -2.1 billion and a huge flight cost. Broken delta-v on such hops is set to 0; any other bad value is logged. |
| **Asteroid Mass Fix** | Pushing a whole asteroid cost far less fuel than carrying a fraction of it as cargo: the game counted only one ship and treated the rock as about 1,000 t whatever it held. Now every ship counts and the rock weighs what it really holds; spawned asteroids get a mass and size from their deposits, class density and some junk rock, and the mass tooltip shows one colour-coded quality line (RICH / FAIR / POOR / JUNK). Rocks too big to crash safely (default limit 2.26e17 kg, about a 60 km rock) are refused for impacts, with a warning as they approach it; the Asteroid Impact Techs data mod raises the limit. Pushes cost much more fuel than before. |
| **Captured Distance Fix** | An asteroid, comet or dwarf planet pushed into a planet's or moon's orbit kept its old distance to the Sun for solar power after a save load (Salacia captured at Venus produced as if it were still in the Kuiper Belt). Captured small bodies now use their parent's distance. |
| **Elevator Load Fix** | Every save load re-sent a space elevator counterweight's whole stock to the planet's low orbit, so free resources piled up around every planet with an elevator. Only the first send, when the elevator is built, happens now. |
| **Year Tick Fix** | Every save load pushed the next yearly event a full year ahead, so population growth and the yearly autosave only happened if you played a whole game year without reloading. Yearly events now fall on 1 January and monthly ones on the 1st. |
| **Magnetosphere Layer Fix** | Switching on the Magnetospheres map layer could show nothing until you hovered over a body's magnetic field value. The button now shows and hides the field of every body. |
| **Drop Ring Fix** | Once an interstellar ship had reached another star, the first ship or cargo you dragged after starting the game opened the bug report window. The game tried to draw a drop ring round the ship there; objects at other stars now get none. |
| **Load Climate Fix** | Loading a save ran about 15 months of rain, freezing and evaporation on every body at once, with no game time passing, so a body that was warming up or cooling down came back with another climate (Europa: saved at 18 °C, loaded at -53 °C). Air, water and ice now stay as saved. |
| **Route Edit Fix** | Editing a surface-to-orbit route listed the company's shared orbital pod next to the route's own ("2 pods"), came up with nothing selected and an empty cargo list and lost the launchers and the name. An edited route now opens as it is. |
| **Contract Station Retarget** | A contract objective "on your space station" stayed tied to the station you built for it; if that station was scrapped or destroyed, the contract could never be finished. The objective moves to another of your stations at the same body (same type first), or goes back to "build a station". |

### Fixes that ship in several mods

On the Workshop, each feature mod also carries the fixes above that touch the same part of the game, so it works right on its own. Subscribing to several of them, or to Bug Fixes as well, is fine: BepInEx loads only the newest copy of each fix (it logs `Skipping [...] because a newer version exists` for the others), and all copies share one config file.

| Fix | Also in |
|---|---|
| Asteroid Mass Fix | Outer Belts, Captured Moons, Impact Materials |
| Captured Distance Fix | Outer Belts, Captured Moons, Realistic Climate, Realistic Mirrors and Shades |
| Fleet Launch Fix | Outer Belts, Captured Moons, Impact Materials, Planner Auto Select |
| Elevator Load Fix | Captured Moons, Impact Materials |
| Cyclic Fastest Fix, Cyclic Fail Reason | Balanced Transfer, Mass Driver Cap, Catapult Cadence |
| Route Save Fix | Mass Driver Cap, Catapult Cadence, Mission Names |
| Delta-V Guard | Balanced Transfer, Far Transfer Window, Planner Auto Select, Captured Moons |
| Year Tick Fix | Habitability Rework, Population Readout |
| Magnetosphere Layer Fix | Realistic Climate, Habitability Rework |
| Load Climate Fix | Realistic Climate |
| Route Edit Fix | Mass Driver Cap, Catapult Cadence, Mission Names |
| Transmitter Fix | Compatibility Patches (with Station Receiver Fix) |
| Station ID Fix, Station Removal Redirect, Station Solar Fix, Contract Station Retarget, Drop Ring Fix | Bug Fixes only |

To switch one of the shared fixes off, use its config file, not the game's Mods menu: the menu switches off one copy, and another copy then loads. Set `Enabled = false` under `[General]` (Captured Distance Fix, Elevator Load Fix and Year Tick Fix have their own switches under `[Fix]`).

To keep the game's cheap asteroid pushes, open `BepInEx\config\com.grimacester.solarexpanse.asteroidmassfix.cfg` (it appears after the first start with the mod), set `Enabled = false` under `[General]` and restart the game. That turns off all of Asteroid Mass Fix: push fuel, asteroid mass and size, and the crash limit. To drop only the crash limit, set `Enabled = false` under `[CrashLimit]` instead.

## Features

| Mod | What it adds |
|---|---|
| **[Balanced Transfer](https://steamcommunity.com/sharedfiles/filedetails/?id=3852161312)** | A third transfer choice between Optimal (long wait, least fuel) and Fastest (huge fuel): the earliest arrival within a fuel budget (default 4x optimal). Regular missions use it by default; cyclic routes get a BALANCED toggle and a readout comparing Optimal, Balanced and the current pick, and every later leg of a Balanced route is planned the same way. Ships without a real transfer (solar sails, mass drivers, moon and orbit legs) are left to the game. |
| **[Mass Driver Cap](https://steamcommunity.com/sharedfiles/filedetails/?id=3852161935)** | Mass drivers, rails and spin launchers on low-gravity bodies have enormous "full" loads, so routes set to wait for a full load sit idle for ages. A full load is capped (default 5,000 t). |
| **[Keep Discovering](https://steamcommunity.com/sharedfiles/filedetails/?id=3852164582)** | Observatories that ran out of asteroids to discover switch back on when new ones appear, and observation (resource exploration) keeps running when new targets appear. Ones you stopped by hand stay off; a target you picked by hand is finished first. Also stops a crash when observing a group (e.g. Centaurs) that contains destroyed objects. |
| **[No Queue Popup](https://steamcommunity.com/sharedfiles/filedetails/?id=3852164981)** | Building something you can't fully afford skips the confirm popup and goes straight into the game's own build queue. Ordering more than you can afford queues the rest instead of silently dropping it. When the first item in a construction queue is waiting for resources, later items whose resources are on hand start (the waiting item keeps first claim). A waiting item's tooltip lists what it needs, what is missing there, and what the surface below or the low orbit holds. |
| **[Planner Auto Select](https://steamcommunity.com/sharedfiles/filedetails/?id=3852165281)** | In the mission planner, the first ship and launch vehicle are selected for you, and the step is skipped when there is only one choice. A ship you drag onto a body stays selected. Going back never auto-advances. |
| **[Enter Confirms](https://steamcommunity.com/sharedfiles/filedetails/?id=3852165859)** | Enter presses Yes / OK on the game's popups, and Next (or schedule on the last page) in the mission planner. |
| **[More Favorites](https://steamcommunity.com/sharedfiles/filedetails/?id=3852166426)** | Raises the cap on favourite bodies (default 25). |
| **[Facility Order](https://steamcommunity.com/sharedfiles/filedetails/?id=3852167616)** | Planet and station pages list finished buildings in a fixed group order (construction, habitation, power, transport, research, food, assembly, mining, production, other, terraforming last) instead of build order. The order is a config option. Display only. |
| **[Mission Names](https://steamcommunity.com/sharedfiles/filedetails/?id=3852167726)** | New missions and routes get short readable names instead of "DESTINATION 12", e.g. `CYC MARS-CERES O2 / CARB`, `SAIL CERES-VESTA H2O` or `CATA ...` for catapult shots. Hand-typed names are kept. Orbits are named by their body alone (`MARS`, not `MARS ORBIT`; `Names.ShowOrbit` brings ORBIT back). A config option renames existing routes once. |
| **[Workable World Government](https://steamcommunity.com/sharedfiles/filedetails/?id=3861741696)** (folder `EarthGov`; the game's Mods list calls it EarthGov Economy) | In the base game, Earth's industry never grows, its deposits and power plants run dry, and prices only climb. Now Earth runs real factories, farms, mines and power plants sized for the start date. It grows slowly every year, adds up to 3% a year of what you buy out, keeps five years of its own use and sells the rest, and prices follow what is in storage. Low stocks bring a notice and a higher price, and an emergency supply if nobody helps. A new contract, Fusion for Earth, builds a reactor that closes the coal plants. **Launch Fuel Fix** comes with it: the base game sells you missing launch fuel that nobody has (you pay, and it is created from nothing); now it is bought from the real offers on your home body, and with too little for sale you can't launch. `WhenTooLittleIsForSale = Allow` brings the old way back. Existing saves: Earth's buildings and deposits are changed to match the date and its prices are reset once, so back up first. |
| **[Outer Belts](https://steamcommunity.com/sharedfiles/filedetails/?id=3854682940)** | New asteroid groups beyond the main belt, for gases the base game barely has. **Kuiper Belt** (31-50 AU): Orcus, Salacia, 2002 MS4, Varda, Ixion, Varuna, Huya, Arrokoth plus small bodies, rich in nitrogen, CO2 and noble gas; one in four random Kuiper objects is a ~200 km giant, too big to crash, for end-game mining and colonies. **Centaurs** (scattered between Jupiter and Neptune): Chariklo, Chiron, Bienor, Pholus and others, rich in CO2 and nitrogen. Named bodies have real orbits and sizes, the same deposits and look in every game, and are known from the start; small ones are found by observatories and refill when destroyed or captured. Big round bodies get a round icon and city lights. A body pushed into orbit around a planet or moon leaves its group. Saves load without the mod (its bodies fall back into the game's Outer Belt). Test on a new game first. |
| **[Catapult Cadence](https://steamcommunity.com/sharedfiles/filedetails/?id=3854685423)** | A magnetic catapult on a cyclic route fires one pod and then sits idle until it lands, about once a year. Now each catapult route can fire again 30 days (configurable) after its last shot: the pod in flight carries on as an ordinary mission and the route moves to a fresh pod. Pods stay on the map; their path lines are hidden. |
| **[Captured Moons](https://steamcommunity.com/sharedfiles/filedetails/?id=3854686141)** | An asteroid or comet moved into orbit around a body shows in that body's bottom-bar moon popup (the game only listed real moons and orbits), including ones captured around a moon, and leaves it when used as an elevator counterweight or destroyed. Drawn sizes follow real sizes on a softened curve: a captured body is always drawn smaller than the moon it circles, and the moons the game draws all at one size (Mimas as big as Ganymede) differ too (config: SizeCurve, or off). Whole asteroids can be pushed into a moon's orbit, and are drawn circling that moon. Chosen moon orbits (default Luna) are listed under their planet. A rock captured out of one of the game's belts frees its slot, so the belt grows one replacement. |
| **[Population Readout](https://steamcommunity.com/sharedfiles/filedetails/?id=3854686970)** | The human resource tooltip's "Population Growth: 35023%" reads as what it is, "Births per year: ~350 (0.85% of population)". The comm-sat "Population Growth Modifier: 106%" reads "Population Growth Bonus: +6% (max +10%)", with rows for how many people the satellites cover and how many more satellites would cover everyone. |
| **[Impact Materials](https://steamcommunity.com/sharedfiles/filedetails/?id=3854684722)** | Crashing an asteroid into a body: volatiles (water, CO2, nitrogen, ...) vaporize into the target's atmosphere instead of becoming ground deposits; stored raw materials become new deposits; manufactured goods are destroyed as before; ships' propellant, population and space modules go to the target's low orbit with the ships; buildings are scrapped at the normal return. The crash notice lists the asteroid's deposits and which go into the air. A space elevator's counterweight deposits move to the planet when the elevator is built, at doubled quality. |
| **[Mirror Station Keeping](https://steamcommunity.com/sharedfiles/filedetails/?id=3854687802)** | Merged into Realistic Mirrors and Shades 1.4.0 (its settings are copied over on first launch). Remove it when you update Realistic Mirrors and Shades; while both are installed, this one keeps placing the models. |
| **[Realistic Mirrors and Shades](https://steamcommunity.com/sharedfiles/filedetails/?id=3854688547)** (folder `MirrorReadout`; includes Mirror Station Keeping since 1.4.0, and on the Workshop the Solar Cannon data, which needs Teddit) | Space shades and mirrors follow real optics instead of flat game rules, and are drawn where they belong. A shade blocks a fixed area (a 978 km square, 956,000 km2) of its body's sunlit disc, so to block ~80% of the sunlight Mercury needs 16 shades and Venus 97 (game: 134 each). A mirror (950,000 km2) beams sunlight that spreads at the Sun's apparent width, so a mirror near its target delivers all its light and a far one almost none (Mercury to Europa: game +6.2% per mirror, realistic ~0; a mirror orbiting Europa +12%). Station keeping: shades sit as an edge-to-edge block between the body and the Sun, facing it; mirrors as a ring over the day-night line, tilted between Sun and body, moving farther out when they would not fit side by side. One model per unit (the game drew one per stack), at true size, and units finished mid-game appear straight away. The mirror tooltip and Facility Info show a temperature line for every aimed target. Config `Physics.Model = Game` keeps the game's rules. With the Solar Cannon data mod: mirrors cost a quarter as much, and the Solar Cannon beams sunlight that does not spread, for heating distant worlds (drawn as a flat ring); the readout shows one row per aimed body. | 1.7.0: the first load of a game turns mirrors aimed only at other planets into Solar Cannons, same count and aim (`[Convert] OffTargetMirrorsToCannons`). Before removing the mod, set `[Convert] RevertCannonsToMirrors = true`, load and save: the game deletes buildings whose mod is gone.
| **[Realistic Climate](https://steamcommunity.com/sharedfiles/filedetails/?id=3855225274)** (folder `RealisticClimate`) | Planets settle at their real temperatures and react to changes in their air the way real planets do. The game's greenhouse curves let water vapour run away (Earth ~62 °C, Titan ~100 °C, gas giants thousands of degrees) and its albedo never changes. This keeps the game's sunlight, mirrors, shades and evaporation, and replaces the greenhouse effect and the albedo with a model fitted to real planets: per-gas absorption bands, collision absorption of gas pairs (nitrogen-methane warms Titan), water clouds (they reflect sunlight and trap heat), ice and snow, oceans, Rayleigh scattering, Venus's sulfuric clouds (they thin as its air is removed) and Titan's methane haze (it absorbs sunlight high up and cools the surface). Earth 15 °C, Venus 464 °C, Mars -61 °C, Titan -178 °C (-188 °C without methane), giant planets at their 1 bar temperatures; doubling CO2 warms Earth ~2.9 °C. Condensation stays the game's (its vapour limit is about half of real saturation, the average humidity of real air), except that giant planets keep their gases mixed (and thaw what the game froze out), a gas above its critical temperature cannot condense, and methane and CO2 get real boiling points, so methane rains into lakes on Titan. Config `Climate.Model = Game` turns it all off; every number is in the config. A test harness (`RealisticClimate\sim`, Node: `run.js`, `fit.js`) runs both models on real and in-game air. **Air chemistry** (`[Chemistry]`): methane and hydrogen react with oxygen in the air and turn into water and CO2 over roughly a century (faster with more light and humidity, `Speed` in the config). Space shades and mirrors shrink the day/night swing. The ideas for the air chemistry and for this come from Lazy Ranma, see [Credits](#credits). Habitability and population growth moved to Habitability Rework in 1.13.0; without it the game's own apply. |
| **[Habitability Rework](https://steamcommunity.com/sharedfiles/filedetails/?id=3861051121)** (folder `HabitabilityRework`, needs [Teddit](https://steamcommunity.com/sharedfiles/filedetails/?id=3830119104); made with Realistic Climate) | Where people live matters. **Habitability** (`[Habitability] Model = Realistic`): the score comes from what living there does to people: gravity, radiation dose indoors and outdoors (air column, solar storms, giant-planet belts, magnetic shields), the gear needed outdoors, confinement, explosive air and volcanism, for each kind of housing a colony has (surface, underground, lava tube, floating city, spin habitat, station); tooltips show each part. Colony supply use x5 (`SupplyMultiplier`), lowered by better habitability; colonists return 0.53 water per supply eaten (about half the farm water with no techs, about 90% with all hydroponics techs). Crew compartments house overflow people. **Population growth** comes from housing, food in stock and habitability (default up to 1%/yr). Its Teddit data (in the same folder) adds settlement, station and deployable magnetic shields, lava-tube cities, floating cities for Venus and Titan and gravity countermeasures; the old planet-wide magnetosphere generators are retired and contracts that asked for them ask for shields. Before 2.0.0 the code was part of Realistic Climate; settings are copied from its cfg on first start. Install: the whole folder goes to `BepInEx\plugins\HabitabilityRework\` (not `TedditMods`). |
| **Orbital Gas Boost** (GitHub only, not on the Workshop) | The Orbital Gas Extractor's output is multiplied (default x4, `Rate.Multiplier`), for the player only unless `AllCompanies` is on. A Jupiter extractor makes about 111 t a year instead of ~28. |
| **[Far Transfer Window](https://steamcommunity.com/sharedfiles/filedetails/?id=3854683890)** | Impulse missions from far bodies (Pluto, Orcus, ...) to the inner planets could not be planned ("Can't plan mission with impulse propulsion"): the planner's chart only covered flights of about 2.5 years, a small part of the 45-year minimum-energy time, where the game's trajectory solver fails. For such pairs the chart now reaches 1.2 times the minimum-energy time; the game's fast flights stay on it. |

## Teddit data mods

These are data mods for [Teddit](https://steamcommunity.com/sharedfiles/filedetails/?id=3830119104) by TT Petica (needs Teddit installed). Copy the folder into `BepInEx\plugins\TedditMods\` (for example `BepInEx\plugins\TedditMods\HabitabilityRework\teddit.json`).

| Data mod | Pairs with | What it adds |
|---|---|---|
| **Solar Cannon** (ships inside Realistic Mirrors and Shades, in the `MirrorReadout` folder) | Realistic Mirrors and Shades | Orbital mirrors at a quarter of the materials and upkeep, and the Solar Cannon facility and tech: an orbital array that turns sunlight into a beam that does not spread. |
| **Asteroid Impact Techs** (ships inside Impact Materials, in the `ImpactMaterials` folder) | Asteroid Mass Fix | Precision De-orbit (doubles the crash limit) and Tidal Breakup Delivery (crash limit 2.5e18 kg). |

## Compatibility patches for other mods

On the Steam Workshop as one item: [Compatibility Patches](https://steamcommunity.com/sharedfiles/filedetails/?id=3852159821).

These fix bugs in other people's mods, without changing their files. Each needs the mod it patches (it does nothing, or does not load, without it). All credit for the originals goes to their authors.

| Patch | For | What it fixes |
|---|---|---|
| **Deposit Selector Fix** | [Deposit Selector](https://steamcommunity.com/sharedfiles/filedetails/?id=3848335110) by DartMada | Its save step crashed on objects with no deposit list, so choices were never saved and reset on load. Also, un-selecting the last deposit of a resource stopped all mining of it; now that resource goes back to normal mining. |
| **Teddit Orbit Fix** | [Teddit](https://steamcommunity.com/sharedfiles/filedetails/?id=3830119104) by TT Petica | Teddit's launch-cost patch for removed orbits fails to apply (the game method is ambiguous), so it is re-applied to the right overload. |
| **Station Receiver Fix** | Teddit | Teddit's fuel-burning energy patch replaces the power production of every space module, which skipped the station power receiver, so receivers produced nothing. The receiver's own logic runs again. Also fixes the base game's "Receiver removed" warning, which only checked ground receivers. |
| **Lag Fix** | [Life Support Tracker](https://github.com/jfmmm/SolarExpanse_LifeSupportTracker), [Power Tracker](https://github.com/jfmmm/SolarExpanse_PowerTracker) by jfmmm, and Teddit | The two trackers rebuilt their panels every 5 s even while closed; now only while open. Teddit's per-tick energy debug lines (tens of thousands per session) are dropped from the log; its warnings stay. Each part can be switched off. |
| **UXTweaks Trim** | [UXTweaks](https://github.com/Kahitar/SolarExpanse_UXTweaks) by Kahitar | Keeps the SPACECRAFT and LAUNCH VEHICLES lists on a planet page as scrolling lists (4 rows by default) so a long build queue no longer runs over the sections below; re-sizes UXTweaks' expanded planet-page lists when rows arrive late (cyclic routes showed only a few rows), caps icon grids at 7 per row (the 8th was cut off), and can switch off its planet-page cargo rows. |

## Install

**Steam Workshop:** subscribe to the items you want (links above), or to everything at once with the [Grimace's Playset](https://steamcommunity.com/sharedfiles/filedetails/?id=3852169575) collection (it also has the mods by others I play with). The game copies them into `BepInEx\plugins` for you. BepInEx 5 is still required.

**Manual:**


1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (x64, Mono) into the game folder, if you don't already have it.
2. Download the zip from [Releases](../../releases).
3. Copy each mod folder you want into `Solar Expanse\BepInEx\plugins\`, so you end up with, for example, `BepInEx\plugins\RouteSaveFix\RouteSaveFix.dll`.
4. Start the game. Each mod writes one "active" line to `BepInEx\LogOutput.log`.

To remove a mod, delete its folder (a fix that came with several mods stays until the last of them is gone). None of them changes your save format.

## Building

1. Get a modern C# compiler: download the [Microsoft.Net.Compilers.Toolset](https://www.nuget.org/packages/Microsoft.Net.Compilers.Toolset) package (it is a zip) and unpack it to `tools\roslyn\` in this folder.
2. Run `.\build.ps1 -Unsigned` (add `-Game "<path to Solar Expanse>"` if the game isn't in the default Steam folder). `-Unsigned` skips the author's private release stamp; everything else is identical.
3. The DLLs appear in `out\`. `.\package.ps1 -Out <folder> -Previous <earlier releases>` sorts them into the Workshop items listed in `workshop-items.psd1` and checks that every changed fix has a higher version than any released copy.

The build references the game's own DLLs from your install. None of them are included here.

## Authorship

All mods here are written by **grimacester** and first published in this repository and on the author's Steam Workshop page. Every DLL names its author in its file properties (Company, Copyright) and writes `<Mod> <version> by grimacester - https://github.com/grimacester/solar-expanse-mods (MIT License)` to `BepInEx\LogOutput.log` at startup.

- Every release lists the SHA-256 hash of each DLL in its notes and in `SHA256SUMS.txt`. Check a copy with `(Get-FileHash <file>.dll -Algorithm SHA256).Hash`.
- Official release builds also carry a private authorship mark that only the author's key can produce. Key fingerprint (published 2026-12-14): `95d1105fc582988f80062f9516a302e46155f153c8a37ebc3da8fb466b20a763`.
- The MIT License lets anyone reuse and share this code, but only with the copyright notice and license kept (they are in each DLL and in [LICENSE](LICENSE)). A copy that drops them or claims someone else wrote it breaks the license.

## Credits

**Lazy Ranma**, author of [Alternative Habitability Model](https://steamcommunity.com/sharedfiles/filedetails/?id=3834246135) ([source](https://github.com/lazyranma/SEAlternativeHabitabilityModel), MIT License), had these ideas first. Realistic Climate and Habitability Rework have their own versions, written from scratch, and they behave differently:

| Idea from Alternative Habitability Model | What changed here |
|---|---|
| Methane and hydrogen in the air react with oxygen into water and CO2 | Paced for play: about 100 years on a mirror-lit Titan, instead of Earth-like lifetimes that depend on the oxygen pressure. It ends when the scarcer gas runs out. Humid air speeds it up 3 times, not 40. Air burns only above the autoignition temperature; the original also has spark fires in colder air. The autoignition temperatures and the humidity reference are the original's. |
| Explosive air depends on the fuel-to-oxygen ratio, with a lean and a rich limit, for methane and hydrogen | In Habitability Rework: used for the habitability score and outdoor gear, not to burn the air. The methane limits are the original's; the hydrogen limits and the least oxygen for methane differ. |
| Shades and mirrors change the day/night temperature swing | One factor on Realistic Climate's own swing, equal up and down. The original replaces the game's swing with separate day and night temperatures, and splits mirror light between the two sides by a setting; here mirrors light both sides alike. |

The two mods change the same parts of the game, so use one or the other.

## Reporting problems

Open an [issue](../../issues) with your `BepInEx\LogOutput.log` attached and what you were doing.

## License

MIT, see [LICENSE](LICENSE).
