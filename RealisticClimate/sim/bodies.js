// Body data for the harness. ids are Solar Expanse ObjectInfo ids (same in every new game of the
// "REALISTIC SOLAR SYSTEM" start). a = SolarBody.a (AU) the game uses (checked from airless bodies' saved temperatures).
// real: NASA planetary fact sheet / mission data. Mean surface temperature (giants: at the 1 bar level).
// R: mean radius (km). realAir: pressure in atm and mole fractions (dry air; water is computed from temperature).
'use strict';
module.exports = [
  { id: 10,  name: 'MERCURY',  R: 2440, a: 0.387,  realT: 440, realAir: null },
  { id: 24,  name: 'VENUS',    R: 6052, a: 0.723,  realT: 737, realAir: { P: 92.0 / 1.01325, x: { co2: 0.965, nitrogen: 0.035 } } },
  { id: 66,  name: 'EARTH',    R: 6371, a: 1.0,    realT: 288, realAir: { P: 1.0, x: { nitrogen: 0.7808, oxygen: 0.2095, noblegas: 0.0093, co2: 415e-6 } }, water: true },
  { id: 87,  name: 'LUNA',     R: 1737, a: 1.0,    realT: 253, realAir: null },
  { id: 59,  name: 'MARS',     R: 3390, a: 1.524,  realT: 210, realAir: { P: 0.00610 / 1.01325, x: { co2: 0.9532, nitrogen: 0.026, noblegas: 0.019, oxygen: 0.0017 } }, water: true },
  { id: 86,  name: 'CERES',    R: 470, a: 2.768,  realT: 168, realAir: null },
  { id: 56,  name: 'JUPITER',  R: 69911, a: 5.2028, realT: 165, giant: true },
  { id: 91,  name: 'IO',       R: 1822, a: 5.2028, realT: 110, realAir: null },
  { id: 92,  name: 'EUROPA',   R: 1561, a: 5.2028, realT: 102, realAir: null },
  { id: 93,  name: 'GANYMEDE', R: 2634, a: 5.2028, realT: 110, realAir: null },
  { id: 94,  name: 'CALLISTO', R: 2410, a: 5.2028, realT: 134, realAir: null },
  { id: 73,  name: 'SATURN',   R: 58232, a: 9.537,  realT: 134, giant: true },
  { id: 98,  name: 'TITAN',    R: 2575, a: 9.537,  realT: 94,  realAir: { P: 1.467 / 1.01325, x: { nitrogen: 0.95, fuel: 0.049, hydrogen: 0.001 } }, water: true },
  { id: 101, name: 'ENCELADUS',R: 252, a: 9.537,  realT: 75,  realAir: null },
  { id: 74,  name: 'URANUS',   R: 25362, a: 19.19,  realT: 76,  giant: true },
  { id: 68,  name: 'NEPTUNE',  R: 24622, a: 30.07,  realT: 72,  giant: true },
  { id: 113, name: 'TRITON',   R: 1353, a: 30.07,  realT: 38,  realAir: { P: 1.4e-5, x: { nitrogen: 0.9999 } } },
  { id: 8,   name: 'PLUTO',    R: 1188, a: 39.48,  realT: 44,  realAir: { P: 1.0e-5, x: { nitrogen: 0.99, fuel: 0.005 } } },
];
