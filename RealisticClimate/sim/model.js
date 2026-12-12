// Synthetic test harness for Realistic Climate.
// Needs data\game-curves.txt (the game's optical-depth curves, from a Teddit resources dump) and data\*.json (save extracts);
// both stay out of git.
// Re-implements the game's temperature model (HabitabilityParametersNew::UpdateTemperature, build 0.26.12.2.15)
// and the Realistic model the mod uses, so both can be run on real-world and in-game atmospheres.
'use strict';
const fs = require('fs');
const path = require('path');

const SIGMA = 5.670374e-8, S0 = 1361, ATM = 101325, KELVIN = 273.15;
// Molar masses (g/mol). The game's own values are serialized; these reproduce its saved temperatures within 3%.
const MOLAR = { nitrogen: 28, oxygen: 32, co2: 44, water: 18, noblegas: 40, hydrogen: 2, hel3: 3, fuel: 16 };

// ---------- game curves (Unity AnimationCurve, weighted Bezier) ----------
const CURVES = {};
(function load() {
  const txt = fs.readFileSync(path.join(__dirname, 'data', 'game-curves.txt'), 'utf8').split('== ').filter(Boolean);
  for (const blk of txt) {
    const name = blk.split(/\s/)[0], keys = [];
    const re = /time: (\S+)\s+value: (\S+)\s+inTangent: (\S+)\s+outTangent: (\S+)\s+weightedMode: (\S+)\s+inWeight: (\S+)\s+outWeight: (\S+)/g;
    let m;
    while ((m = re.exec(blk))) keys.push({ t: +m[1], v: +m[2], it: +m[3], ot: +m[4], wm: m[5], iw: +m[6], ow: +m[7] });
    CURVES[name] = keys;
  }
})();
function curve(name, x) {
  const k = CURVES[name];
  if (!k || !k.length) return 0;
  if (x <= k[0].t) return k[0].v;
  if (x >= k[k.length - 1].t) return k[k.length - 1].v;
  let i = 0; while (x > k[i + 1].t) i++;
  const a = k[i], b = k[i + 1], dt = b.t - a.t;
  const w0 = (a.wm === 'Out' || a.wm === 'Both') ? a.ow : 1 / 3, w1 = (b.wm === 'In' || b.wm === 'Both') ? b.iw : 1 / 3;
  const P = [[a.t, a.v], [a.t + w0 * dt, a.v + w0 * dt * a.ot], [b.t - w1 * dt, b.v - w1 * dt * b.it], [b.t, b.v]];
  const bz = (u, j) => { const m = 1 - u; return m * m * m * P[0][j] + 3 * m * m * u * P[1][j] + 3 * m * u * u * P[2][j] + u * u * u * P[3][j]; };
  let lo = 0, hi = 1;
  for (let n = 0; n < 60; n++) { const u = (lo + hi) / 2; if (bz(u, 0) < x) lo = u; else hi = u; }
  return bz((lo + hi) / 2, 1);
}

// ---------- atmosphere helpers ----------
// gases: { name: mass } (game units). pressureAtm: game pressure (mass / ideal mass).
// Returns partial pressures in Pa: mole fraction x pressure (as the game does).
function partials(gases, pressureAtm) {
  let mol = 0; for (const [n, m] of Object.entries(gases)) if (m > 0) mol += m / (MOLAR[n] || 30);
  const out = {};
  if (mol <= 0) return out;
  for (const [n, m] of Object.entries(gases)) if (m > 0) out[n] = (m / (MOLAR[n] || 30)) / mol * pressureAtm * ATM;
  return out;
}
function teq(b) { // b: { S (W/m2 at body incl. mirrors/shades), albedo, internalFlux }
  return Math.pow(Math.max(b.S * (1 - b.albedo) / (4 * SIGMA), (b.internalFlux || 0) / (4 * SIGMA)), 0.25);
}

// ---------- the game's model ----------
function gameTau(pp, g) {
  let t = 0; const parts = {};
  for (const [n, p] of Object.entries(pp)) { const ti = curve(n, p) * (p / g); parts[n] = ti; t += ti; }
  return { tau: t, parts };
}
function gameTemp(b, pp) { const r = gameTau(pp, b.g); return { T: teq(b) * Math.pow(1 + 0.75 * r.tau, 0.25), tau: r.tau, parts: r.parts }; }

// ---------- the Realistic model ----------
// Per gas: tau_i = A ln(1 + u/U) (P/1 atm)^n  +  B u P   with u = p_i / g (column mass, kg/m2), P total pressure (atm).
//   A ln term: absorption bands that saturate (doubling CO2 adds a fixed amount), widened by pressure.
//   B term: collision-induced / continuum absorption, grows with column x pressure (Venus, Titan, dense air).
// Giant planets (named giants, or any body with H2+He > half the air above GiantMinAtm): temperature at the 1 bar level.
//   Teff = ((S(1-A)/4 + internal heat) / sigma)^1/4, tau = GiantOpacity x (1 atm / g) x (Teff/100 K)^GiantOpacityTempExp
//   (gas column above the 1 bar level, H2 collision-induced absorption weaker when cold), T = Teff (1 + 0.75 tau)^1/4.
const DEFAULT = {
  n: 0.33,
  gas: {
    co2:      { A: 0.052, U: 0.0352, B: 1.40e-6 },
    water:    { A: 0.20,  U: 6.16,   B: 1.0e-5 },
    nitrogen: { A: 0,     U: 1,      B: 1.94e-6 },
    fuel:     { A: 0.02,  U: 0.01,   B: 0 },       // the game's methane stand-in (Titan, Uranus, Neptune)
    hydrogen: { A: 0,     U: 1,      B: 4.0e-6 },
    oxygen:   { A: 0,     U: 1,      B: 1.0e-7 },
    noblegas: { A: 0,     U: 1,      B: 0 },
    hel3:     { A: 0,     U: 1,      B: 0 },
  },
  giantMinAtm: 10, giantOpacity: 4.66e-4, giantOpacityTempExp: 1.69,
  internalHeat: { JUPITER: 5.4, SATURN: 2.0, URANUS: 0.04, NEPTUNE: 0.43 }, // W/m2, real
};
function realTau(pp, g, P, prm) {
  let t = 0; const parts = {};
  const broad = Math.pow(Math.max(P, 1e-9), prm.n);
  for (const [n, p] of Object.entries(pp)) {
    const c = prm.gas[n]; if (!c) continue;
    const u = p / g;
    const ti = (c.A > 0 ? c.A * Math.log(1 + u / c.U) * broad : 0) + c.B * u * P;
    parts[n] = ti; t += ti;
  }
  return { tau: t, parts };
}
function isGiant(gases, P, prm, name) {
  if (name && prm.internalHeat[name] !== undefined) return true;
  const tot = Object.values(gases).reduce((a, b) => a + b, 0);
  return P > prm.giantMinAtm && tot > 0 && ((gases.hydrogen || 0) + (gases.hel3 || 0)) / tot > 0.5;
}
function realTemp(b, gases, P, prm) {
  prm = prm || DEFAULT;
  if (isGiant(gases, P, prm, b.name)) {
    const q = prm.internalHeat[b.name] !== undefined ? prm.internalHeat[b.name] : (b.internalFlux || 0);
    const te = Math.pow((b.S * (1 - b.albedo) / 4 + q) / SIGMA, 0.25);
    const tau = prm.giantOpacity * (ATM / b.g) * Math.pow(te / 100, prm.giantOpacityTempExp);
    return { T: te * Math.pow(1 + 0.75 * tau, 0.25), tau, parts: { giant: tau }, giant: true };
  }
  const pp = partials(gases, P);
  const r = realTau(pp, b.g, P, prm);
  return { T: teq(b) * Math.pow(1 + 0.75 * r.tau, 0.25), tau: r.tau, parts: r.parts, pp };
}

// ---------- water vapour coupling (the game evaporates toward saturation at the mean temperature) ----------
const L_GAME = 50000, R = 8.314, T_BOIL = 373;
function psatGame(T) { return ATM * Math.exp(-L_GAME / R * (1 / T - 1 / T_BOIL)); }
// vapour mass that gives partial pressure p_sat(T) (capped by the water the body has)
function vapourFor(T, dry, ideal, waterAvail) {
  const target = psatGame(T);
  let lo = 0, hi = Math.max(waterAvail, 0);
  const pw = (m) => { const g = Object.assign({}, dry, { water: m }); const P = Object.values(g).reduce((a, b) => a + b, 0) / ideal; return (partials(g, P).water || 0); };
  if (pw(hi) <= target) return hi;
  for (let i = 0; i < 80; i++) { const mid = (lo + hi) / 2; if (pw(mid) < target) lo = mid; else hi = mid; }
  return (lo + hi) / 2;
}
// Model temperature F(T) when the vapour sits at saturation for temperature T.
function withVapour(model, b, dry, ideal, waterAvail, T, prm) {
  const m = vapourFor(T, dry, ideal, waterAvail);
  const gases = Object.assign({}, dry, { water: m });
  const P = Object.values(gases).reduce((a, c) => a + c, 0) / ideal;
  const r = model === 'game' ? gameTemp(b, partials(gases, P)) : realTemp(b, gases, P, prm);
  return Object.assign(r, { vapour: m, P });
}
// Fixed points of T -> F(T) on a grid; stable where F - T crosses from + to -.
function equilibria(model, b, dry, ideal, waterAvail, prm, Tmin = 30, Tmax = 900) {
  const pts = []; let prev = null;
  for (let T = Tmin; T <= Tmax; T += 0.5) {
    const r = withVapour(model, b, dry, ideal, waterAvail, T, prm), d = r.T - T;
    if (prev && Math.sign(d) !== Math.sign(prev.d) && prev.d !== 0) pts.push({ T: T - 0.25, stable: prev.d > 0, vapour: r.vapour, P: r.P });
    prev = { d };
  }
  return pts;
}
// Where the game would end up from a starting temperature (damped iteration, like the slow evaporation).
function settle(model, b, dry, ideal, waterAvail, T0, prm) {
  let T = T0, r;
  for (let i = 0; i < 4000; i++) { r = withVapour(model, b, dry, ideal, waterAvail, T, prm); const nT = T + 0.05 * (r.T - T); if (Math.abs(nT - T) < 1e-5) { T = nT; break; } T = nT; }
  r = withVapour(model, b, dry, ideal, waterAvail, T, prm);
  return Object.assign(r, { Tsettled: T });
}

module.exports = { SIGMA, S0, ATM, KELVIN, MOLAR, curve, partials, teq, gameTemp, gameTau, realTemp, realTau, isGiant, psatGame, vapourFor, withVapour, equilibria, settle, DEFAULT };
