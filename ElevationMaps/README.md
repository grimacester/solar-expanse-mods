# Elevation Maps

Height maps for the planets and moons of Solar Expanse. Other mods are welcome to build on them.

## Use the maps from another mod

The map is the `_HeightMap` texture of the planet's material (grey). Brightness 0 to 1 is the share of the surface that lies lower. So a place is under water where the map is darker than the material's `_WaterIntensity`.

```csharp
// picture = name of the material's _Texture, for example "Mars8K"
bool ok = ElevationMaps.Plugin.TryGet(picture, out Texture2D map, out float[] metres, out float measured);
```

- `map`: the texture. The CPU can't read it directly, blit it to a RenderTexture first.
- `metres[i]`: the height at brightness i/255, in metres. For estimated worlds this is an estimate too.
- `measured`: the share of the map that comes from spacecraft data, 0 to 1.
- `TryGet` returns false while the map is loading, when the picture is unknown, and when the mod is switched off.

GUID: `com.grimacester.solarexpanse.elevationmaps`. The mod raises `_WaterMaxIntensity` so that the sea covers the right share of the surface. It leaves `_WaterIntensity` to the game.

## File format (.seh)

`maps\<picture name>.seh`, one file for each picture. To add a world, add a file with the name of its picture.

The whole file is a raw deflate stream (no zlib header). Inside, little endian:

| Bytes | Content |
|---|---|
| 4 | `SEH2` |
| 4 | width, int32, a power of two, at most 8192 |
| 4 | height, int32, a power of two, at most 8192 |
| 4 | measured share, float32, 0 to 1 |
| 1024 | 256 x float32: height in metres for brightness 0 to 255 |
| width x height | the map, one byte for each place, packed as below |

Rows run from south to north, columns follow the planet's picture. Each byte is the difference, modulo 256, from a guess made from its neighbours: left + below - below left. In the first row the guess is the left neighbour, in the first column the one below, and for the first byte 0.

`HeightFile.Read` in `ElevationMaps.cs` shows how to unpack it.

## Where the heights come from

- Measured by spacecraft: Mercury, Venus, the Moon, Mars, Ceres, Mimas, Enceladus, Tethys, Dione, Rhea.
- Partly measured, the rest estimated: Pluto (45%), Charon (36%), Titan (27%).
- Estimated from mapped craters, mountains and terrain: Io, Europa, Ganymede, Callisto, Iapetus.
- Made to fit the game's picture: Triton, Ariel, Umbriel, Titania, Oberon. The asteroid and comet maps follow the shapes of the game's own models.

Sources: NASA's Planetary Data System and the USGS Astrogeology Science Center. MOLA (Mars), LOLA (Moon), Magellan (Venus), MESSENGER (Mercury), Dawn, DLR (Ceres, also used for Titania), Cassini: P. Schenk and W. McKinnon (Enceladus), R. Gaskell (Mimas, Tethys, Dione, Rhea), H. Zebker's radar heights and R. Lorenz and colleagues' method (Titan), New Horizons: P. Schenk and colleagues (Pluto, Charon), USGS geologic maps of Io, Europa and Ganymede, and the IAU's list of place names. The changes, the estimates and any mistakes are ours, not theirs.
