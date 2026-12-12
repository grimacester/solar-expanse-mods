// Condensation check: node phases.js
// The game's phase rule (HabitabilityParametersNew::UpdateDepositStates, build 0.26.12.2.15), at equilibrium:
//   vapour target: partial pressure = p_sat(T_mean) = 1 atm x exp(-L/R (1/T - 1/T_boil))  (game L, T_boil per resource)
//   condensed part: liquid if P >= triple point, T_max >= T_melt, T_min <= boiling point at P and P >= p_sat:
//     liquid = a + 0.9 (1 - gas - a), a = share of the day/night swing between melting and boiling; the rest ice.
// Compared with real saturation (Buck 1996 over water / ice) and with what real air holds.
'use strict';
const M = require('./model.js');
const fs = require('fs'), path = require('path');
const R = 8.314;
const GAME = { // from the game's ResourceDefinition.TerraformationInfo (Teddit dump)
  water: { L: 50000, Tb: 373, Tm: 273, triple: 0.00611 },
  co2: { L: 25200, Tb: 217, Tm: 216, triple: 5.11 },
  fuel: { L: 8190, Tb: 88, Tm: 65, triple: 0.15 },
  nitrogen: { L: 5560, Tb: 77, Tm: 63, triple: 0.123 },
  noblegas: { L: 6430, Tb: 87, Tm: 83, triple: 0.681 },
  oxygen: { L: 6820, Tb: 90, Tm: 54, triple: 0.15 },
  hydrogen: { L: 449, Tb: 20, Tm: 14, triple: 0.0695 },
};
const REAL_METHANE = { L: 8190, Tb: 111.7, Tm: 90.7, triple: 0.116 };
const psat = (c, T) => Math.exp(-c.L / R * (1 / T - 1 / c.Tb)); // atm
const buckWater = (Tc) => 611.21 * Math.exp((18.678 - Tc / 234.5) * (Tc / (257.14 + Tc)));
const buckIce = (Tc) => 611.15 * Math.exp((23.036 - Tc / 333.7) * (Tc / (279.82 + Tc)));
const realSat = (Tc) => (Tc >= 0 ? buckWater(Tc) : buckIce(Tc));
const out = [];
const log = (...a) => out.push(a.join(' '));
const pad = (s, n) => String(s).padEnd(n);
const fmtP = (p) => p >= 1000 ? (p / 1000).toPrecision(3) + ' kPa' : p >= 0.01 ? p.toPrecision(2) + ' Pa' : p.toExponential(0) + ' Pa';

log('## A. Water vapour the game allows vs real air (Pa, at the mean temperature)');
log(pad('Mean T', 8), pad('Game limit', 12), pad('Real saturation', 16), pad('Game / real', 12), 'Real air holds');
for (const Tc of [-180, -100, -60, -20, 0, 15, 30, 60, 100]) {
  const g = psat(GAME.water, Tc + M.KELVIN) * M.ATM, r = realSat(Tc);
  log(pad(Tc + ' C', 8), pad(fmtP(g), 12), pad(fmtP(r), 16), pad((g / r * 100).toFixed(0) + '%', 12),
    Tc === 15 ? '~77% at the surface, ~50% averaged through the air column (Earth)' : Tc === -60 ? '~20-40% (Mars: polar caps cold-trap it)' : '');
}

// Liquid / ice split of the condensed water, game rule
function split(Tk, sw, P, c, gasFrac) {
  const TbP = P > 0 ? Math.max(0, 1 / (1 / c.Tb - R / c.L * Math.log(P))) : c.Tb;
  const cl = (x) => Math.max(-1, Math.min(1, x));
  const a = (Math.asin(cl((TbP - Tk) / sw)) - Math.asin(cl((c.Tm - Tk) / sw))) / Math.PI;
  const ok = P >= c.triple && Tk + sw >= c.Tm && Tk - sw <= TbP && P >= psat(c, Tk);
  let liq = ok ? a + 0.9 * (1 - (gasFrac + a)) : 0;
  liq = Math.max(0, Math.min(1 - gasFrac, liq));
  return { liq, ice: Math.max(0, 1 - gasFrac - liq) };
}
log('\n## B. Earth (game rule, swing 23.7 K): where the water sits as the mean temperature changes');
log(pad('Mean T', 8), pad('Vapour', 10), pad('Liquid', 8), pad('Ice', 8), 'Note');
for (const Tc of [40, 15, 5, 0, -10, -20, -24, -25, -40]) {
  const Tk = Tc + M.KELVIN, s = split(Tk, 23.7, 1, GAME.water, 0.003);
  log(pad(Tc + ' C', 8), pad(fmtP(psat(GAME.water, Tk) * M.ATM), 10), pad((s.liq * 100).toFixed(0) + '%', 8), pad((s.ice * 100).toFixed(0) + '%', 8),
    Tc === -24 ? 'last point with liquid oceans: the warmest hour still reaches 0 C' : Tc === -25 ? 'all ice' : '');
}

log('\n## C. Giant planets at their 1 bar temperatures, game rule: share of each gas that would condense');
const save = JSON.parse(fs.readFileSync(path.join(__dirname, 'data', 'ros2021.json'), 'utf8'));
const realT = { 56: 165, 73: 134, 74: 76, 68: 72 }, names = { 56: 'JUPITER', 73: 'SATURN', 74: 'URANUS', 68: 'NEPTUNE' };
for (const id of [56, 73, 74, 68]) {
  const b = save.find((x) => x.id === id), pp = M.partials(b.gas, b.P), parts = [];
  for (const [n, p] of Object.entries(pp)) {
    const c = GAME[n]; if (!c) continue;
    const target = psat(c, realT[id]) * M.ATM;
    if (p > target) parts.push(n + ' ' + (100 * (1 - target / p)).toFixed(target / p > 0.01 ? 0 : 4) + '%');
  }
  log(pad(names[id], 9), pad(realT[id] - 273 + ' C', 7), parts.length ? 'would condense: ' + parts.join(', ') : 'nothing condenses');
}

log('\n## D. Titan methane (game: boils at 88 K; real: 111.7 K)');
{
  const b = save.find((x) => x.id === 98), dry = Object.assign({}, b.gas); delete dry.water;
  const totDry = Object.values(dry).reduce((a, c) => a + c, 0), ideal = totDry ? (Object.values(b.gas).reduce((a, c) => a + c, 0) / b.P) : 1;
  const P = totDry / ideal, pp = M.partials(dry, P), T = 93.5;
  const fuelP = pp.fuel / M.ATM;
  for (const [label, c] of [['game constants', GAME.fuel], ['real constants', REAL_METHANE]]) {
    const lim = psat(c, T);
    const condensed = Math.max(0, 1 - lim / fuelP);
    log(pad(label, 16), 'p_sat at -180 C', lim.toFixed(3), 'atm; methane in air now', fuelP.toFixed(3), 'atm ->', condensed > 0 ? (condensed * 100).toFixed(0) + '% rains out' : 'all stays gas');
  }
  log('real Titan: methane 0.07 atm (4.9% of 1.45 atm), ~50% humidity, lakes and rain at the poles');
}
console.log(out.join('\n'));
