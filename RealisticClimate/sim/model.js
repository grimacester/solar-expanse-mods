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

// ---------- the Realistic model (1.2) ----------
// Greenhouse: per gas tau_i = A ln(1 + u/U) (P/1 atm)^n (absorption bands, saturating), u = p_i / g (kg/m2);
//   plus collision-induced / continuum absorption from gas pairs: (P_atm P_Pa / g) sum_ij x_i x_j b_ij,
//   b_ij = (B_i + B_j)/2 unless a pair is given (N2-CH4 is far stronger than either gas alone: Titan);
//   plus the infrared effect of water clouds.
// Sunlight: Bond albedo from the air and the surface, layer by layer and wavelength by wavelength:
//   organic haze (methane photochemistry, needs CH4/(CO2+O2) > 0.1) on top: reflects a little, absorbs a lot high up
//   (anti-greenhouse); Venus-type sulfuric acid deck (tied to the body's original air column); water clouds
//   (cover from the vapour column); Rayleigh scattering (lambda^-4, per-gas cross-sections); surface (ocean, ice,
//   land; ice where the latitude temperature profile is below the ice line, if there is water to make it).
//   Bodies whose real air is known are calibrated so their real state gives the game's albedo.
// Surface temperature: T^4 = T_eq^4 (1 - gamma/2) (1 + 3/4 tau), gamma = share of absorbed sunlight taken up by haze.
const RAYLEIGH = { nitrogen: 1.02, oxygen: 0.90, noblegas: 0.877, co2: 2.57, water: 0.73, fuel: 2.19, hydrogen: 0.214, hel3: 0.0143 };
const N_EARTH = ATM / (9.80665 * 0.02897); // mol/m2 in Earth's air column
const SPEC = (() => { // solar spectrum (5778 K black body), 0.2-4 um
  const out = []; let sum = 0;
  for (let i = 0; i < 80; i++) {
    const l = 0.2 * Math.pow(20, i / 79), dl = l * Math.log(20) / 79;
    const w = dl / (Math.pow(l, 5) * (Math.exp(14388 / (l * 5778)) - 1)); out.push([l, w]); sum += w;
  }
  out.forEach(o => { o[1] /= sum; o.push(Math.pow(0.55 / o[0], 4)); });
  return out;
})();
const DEFAULT = {
  n: 0.33,
  gas: {
    co2:      { A: 0.052, U: 0.0352, B: 1.40e-6 },
    water:    { A: 0.20,  U: 6.16,   B: 1.0e-5 },
    nitrogen: { A: 0,     U: 1,      B: 1.94e-6 },
    fuel:     { A: 0.02,  U: 0.01,   B: 0 },
    hydrogen: { A: 0,     U: 1,      B: 4.0e-6 },
    oxygen:   { A: 0,     U: 1,      B: 1.0e-7 },
    noblegas: { A: 0,     U: 1,      B: 0 },
    hel3:     { A: 0,     U: 1,      B: 0 },
  },
  pairs: { 'fuel+nitrogen': 9.5e-5, 'nitrogen+nitrogen': 1.0e-6 },
  surf: { ocean: 0.06, ice: 0.50, land: { EARTH: 0.20, VENUS: 0.15, TITAN: 0.20 }, iceAlbedo: { TITAN: 0.20 }, kOcean: 1.238, kSnow: 3.33,
          iceLine: 263.15, weatherAtm: 0.003, latContrast: 0.35, latColumn: 10330, oceanRef: 14.64e6, earthR: 6371 },
  rayleighTau: 0.0963,
  clouds: { cMax: 0.85, K: 0.269, a: 0.5, R: 0.32, tauLW: 0.24, lwExp: 0.28, wRef: 88.5 },
  sulfate: { bodies: { VENUS: 30 }, g: 0.7 },
  haze: { absorb: 0.40, reflect: 0.10, ratioLo: 0.1, ratioHi: 0.2, ch4Half: 2000 },
  refs: {
    EARTH: { P: 1.0, x: { nitrogen: 0.7808, oxygen: 0.2095, noblegas: 0.0093, co2: 415e-6 }, T: 288, liquid: 14.64e6, solid: 0.4635e6, water: true },
    VENUS: { P: 92.0 / 1.01325, x: { co2: 0.965, nitrogen: 0.035 }, T: 737, liquid: 0, solid: 0 },
    MARS:  { P: 0.00610 / 1.01325, x: { co2: 0.9532, nitrogen: 0.026, noblegas: 0.019, oxygen: 0.0017 }, T: 210, liquid: 0, solid: 69130, water: true },
    TITAN: { P: 1.467 / 1.01325, x: { nitrogen: 0.95, fuel: 0.049, hydrogen: 0.001 }, T: 94, liquid: 0, solid: 8.58e6 },
  },
  giantMinAtm: 10, giantOpacity: 4.66e-4, giantOpacityTempExp: 1.69,
  internalHeat: { JUPITER: 5.4, SATURN: 2.0, URANUS: 0.04, NEPTUNE: 0.43 }, // W/m2, real
};
function molFractions(pp) { let P = 0; for (const v of Object.values(pp)) P += v; const x = {}; for (const [n, v] of Object.entries(pp)) x[n] = P > 0 ? v / P : 0; return x; }
function realTau(pp, g, P, prm, extra) {
  let t = 0; const parts = {};
  const broad = Math.pow(Math.max(P, 1e-9), prm.n), x = molFractions(pp), Ppa = P * ATM;
  const names = Object.keys(pp).filter(n => prm.gas[n]);
  for (const n of names) {
    const c = prm.gas[n], u = pp[n] / g;
    const band = c.A > 0 ? c.A * Math.log(1 + u / c.U) * broad : 0;
    let cia = 0;
    for (const m of names) {
      const key = [n, m].sort().join('+');
      const b = prm.pairs[key] !== undefined ? prm.pairs[key] : (c.B + prm.gas[m].B) / 2;
      cia += x[n] * x[m] * b;
    }
    cia *= P * Ppa / g;
    parts[n] = band + cia; t += band + cia;
  }
  if (extra) for (const [k, v] of Object.entries(extra)) { parts[k] = v; t += v; }
  return { tau: t, parts };
}
// two-stream reflectance of a conservative scattering layer
const layerR = (tau, gAsym) => { const s = 0.75 * tau * (1 - gAsym); return s / (1 + s); };
function addLayer(R1, T1, R2, T2) { const d = 1 - R1 * R2; return [R1 + T1 * T1 * R2 / d, T1 * T2 / d]; }
// game rule: share of condensed water that is liquid
function liquidShare(T, sw, P) {
  const Tm = 273, Tb = 1 / (1 / 373 - (8.314 / 50000) * Math.log(Math.max(P, 1e-9)));
  if (!(P >= 0.00611) || T + sw < Tm || T - sw > Tb) return 0;
  const cl = v => Math.max(-1, Math.min(1, v));
  const a = (Math.asin(cl((Tb - T) / sw)) - Math.asin(cl((Tm - T) / sw))) / Math.PI;
  return Math.min(1, a + 0.9 * (1 - a));
}
// Albedo and haze share for a body. env: { T, liquid, solid } (water on the surface, game units), b: { name, albedo, g, R }
function albedoModel(b, pp, P, env, prm) {
  const s = prm.surf, x = molFractions(pp), g = b.g;
  // surface
  const area = Math.pow((b.R || s.earthR) / s.earthR, 2);
  const dl = (env.liquid || 0) / s.oceanRef / area, dt = ((env.liquid || 0) + (env.solid || 0)) / s.oceanRef / area;
  const fo = 1 - Math.exp(-s.kOcean * dl), snow = 1 - Math.exp(-s.kSnow * dt);
  const column = P * ATM / g, dT = s.latContrast * env.T / (1 + column / s.latColumn), T2 = -dT / 1.5;
  let fcold;
  if (T2 > -1e-6) fcold = env.T < s.iceLine ? 1 : 0;
  else { const y = (s.iceLine - env.T) / T2; fcold = y >= 1 ? 0 : y <= -0.5 ? 1 : 1 - Math.sqrt((2 * y + 1) / 3); }
  const weather = P / (P + s.weatherAtm); // ice and snow from weather need air; airless ice is part of the game's albedo
  const fi = fcold * snow * weather;
  const land = s.land[b.name] !== undefined ? s.land[b.name] : b.albedo, ice = s.iceAlbedo[b.name] !== undefined ? s.iceAlbedo[b.name] : Math.max(s.ice, land);
  const As = fi * ice + (1 - fi) * (fo * s.ocean + (1 - fo) * land);
  // air columns (mol/m2)
  let N = 0, tr = 0;
  for (const [n, p] of Object.entries(pp)) { const Ni = p / (g * (MOLAR[n] || 30) / 1000); N += Ni; tr += Ni * (RAYLEIGH[n] || 1); }
  const tauR = prm.rayleighTau * tr / N_EARTH;
  // water clouds
  const cl = prm.clouds, w = (pp.water || 0) / g, xw = w / cl.wRef;
  const c = xw > 0 ? cl.cMax * Math.pow(xw, cl.a) / (Math.pow(xw, cl.a) + cl.K) : 0;
  const cE = cl.cMax / (1 + cl.K);
  const tauCloudLW = xw > 0 ? cl.tauLW * (c / cE) * Math.pow(xw, cl.lwExp) : 0;
  // sulfuric acid deck (bodies that have one), scaled by the air column against the real one
  let Rs = 0;
  const s0 = prm.sulfate.bodies[b.name];
  if (s0) { const ref = prm.refs[b.name]; const Nref = ref ? refColumn(ref, g) : N; Rs = layerR(s0 * N / Nref, prm.sulfate.g); }
  // organic haze
  const hz = prm.haze, ratio = (x.fuel || 0) / Math.max((x.co2 || 0) + (x.oxygen || 0), 1e-12);
  const fr = Math.max(0, Math.min(1, (ratio - hz.ratioLo) / (hz.ratioHi - hz.ratioLo)));
  const Nch4 = (pp.fuel || 0) / (g * 0.016), h = fr * (1 - Math.exp(-Nch4 / hz.ch4Half));
  const ah = hz.absorb * h, Rh = hz.reflect * h, Th = 1 - ah - Rh;
  let A = 0, hazeAbs = 0;
  for (const [, wgt, k] of SPEC) {
    const Rr = layerR(tauR * k, 0);
    const col = (cloud) => {
      let R = Rs, T = 1 - Rs;
      if (cloud) [R, T] = addLayer(R, T, cl.R, 1 - cl.R);
      [R, T] = addLayer(R, T, Rr, 1 - Rr);
      return R + T * T * As / (1 - R * As);
    };
    const Ab = (1 - c) * col(false) + c * col(true);
    A += wgt * (Rh + Th * Th * Ab / (1 - Rh * Ab));
    hazeAbs += wgt * ah * (1 + Th * Ab / (1 - Rh * Ab));
  }
  return { A, gamma: hazeAbs / Math.max(1 - A, 1e-6), c, fi, fo, As, tauR, tauCloudLW, haze: h, Rs };
}
function refColumn(ref, g) { let N = 0; const tot = Object.entries(ref.x).reduce((a, [n, v]) => a + v * (MOLAR[n] || 30), 0); return ref.P * ATM / g / (tot / 1000); }
const refCache = new Map();
function refAlbedo(b, prm) {
  const ref = prm.refs[b.name]; if (!ref) return null;
  const key = b.name + JSON.stringify(prm);
  if (refCache.has(key)) return refCache.get(key);
  const gases = {}; for (const [n, v] of Object.entries(ref.x)) gases[n] = v * (MOLAR[n] || 30);
  if (ref.water) gases.water = 0;
  let pp = partials(gases, ref.P);
  if (ref.water) { pp = Object.assign({}, pp, { water: Math.min(psatGame(ref.T), ref.P * ATM) }); }
  const r = albedoModel(b, pp, ref.P, { T: ref.T, liquid: ref.liquid, solid: ref.solid }, prm).A;
  refCache.set(key, r); return r;
}
function isGiant(gases, P, prm, name) {
  if (name && prm.internalHeat[name] !== undefined) return true;
  const tot = Object.values(gases).reduce((a, b) => a + b, 0);
  return P > prm.giantMinAtm && tot > 0 && ((gases.hydrogen || 0) + (gases.hel3 || 0)) / tot > 0.5;
}
// env: { T (start guess, K), liquid, solid } ; b.albedo = the game's albedo
function realTemp(b, gases, P, prm, env) {
  prm = prm || DEFAULT; env = env || {};
  if (isGiant(gases, P, prm, b.name)) {
    const q = prm.internalHeat[b.name] !== undefined ? prm.internalHeat[b.name] : (b.internalFlux || 0);
    const te = Math.pow((b.S * (1 - b.albedo) / 4 + q) / SIGMA, 0.25);
    const tau = prm.giantOpacity * (ATM / b.g) * Math.pow(te / 100, prm.giantOpacityTempExp);
    return { T: te * Math.pow(1 + 0.75 * tau, 0.25), tau, parts: { giant: tau }, giant: true, A: b.albedo };
  }
  const pp = partials(gases, P);
  const Aref = refAlbedo(b, prm), Am0 = albedoModel(b, pp, P, Object.assign({}, env, { T: env.T || 250 }), prm);
  let T = env.T || 250, r, al;
  for (let i = 0; i < 60; i++) {
    al = i === 0 && !env.T ? Am0 : albedoModel(b, pp, P, Object.assign({}, env, { T }), prm);
    const A = prm.fixAlbedo ? b.albedo : Math.max(0.02, Math.min(0.95, Aref ? al.A * b.albedo / Aref : al.A));
    const tq = Math.pow(Math.max(b.S * (1 - A) / (4 * SIGMA), (b.internalFlux || 0) / (4 * SIGMA)), 0.25);
    r = realTau(pp, b.g, P, prm, al.tauCloudLW > 0 ? { clouds: al.tauCloudLW } : null);
    const nT = tq * Math.pow((1 - al.gamma / 2) * (1 + 0.75 * r.tau), 0.25);
    r.A = A; r.teq = tq; r.al = al;
    if (Math.abs(nT - T) < 0.001) { T = nT; break; }
    T = T + 0.5 * (nT - T);
  }
  return Object.assign(r, { T, pp });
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
// Other gases the game condenses (Phases.RealBoilingPoints): capped at saturation for the mean temperature, unless
// above their critical temperature. Methane uses half its real vapour pressure (Tb 124 K: 0.08 atm at 94 K, real 0.16), as
// the game's water numbers do: real air averages ~50% humidity (Titan near the surface: 45-50%).
const PHASE = { fuel: { L: 8190, Tb: 124, Tc: 190.56 }, co2: { L: 25200, Tb: 194.7, Tc: 304.13 }, nitrogen: { L: 5560, Tb: 77, Tc: 126.19 } };
function condense(dry, ideal, T) {
  const out = Object.assign({}, dry);
  for (let pass = 0; pass < 2; pass++)
    for (const [n, c] of Object.entries(PHASE)) {
      if (!(dry[n] > 0) || T > c.Tc) continue;
      const ps = ATM * Math.exp(-c.L / R * (1 / T - 1 / c.Tb));
      const pp = (mm) => { const g = Object.assign({}, out, { [n]: mm }); const P = Object.values(g).reduce((a, x) => a + x, 0) / ideal; return partials(g, P)[n] || 0; };
      if (pp(dry[n]) <= ps) { out[n] = dry[n]; continue; }
      let lo = 0, hi = dry[n];
      for (let i = 0; i < 60; i++) { const mid = (lo + hi) / 2; if (pp(mid) < ps) lo = mid; else hi = mid; }
      out[n] = lo;
    }
  return out;
}
function withVapour(model, b, dry0, ideal, waterAvail, T, prm) {
  const dry = model === 'game' ? dry0 : condense(dry0, ideal, T);
  const m = vapourFor(T, dry, ideal, waterAvail);
  const gases = Object.assign({}, dry, { water: m });
  const P = Object.values(gases).reduce((a, c) => a + c, 0) / ideal;
  const cond = Math.max(0, waterAvail - m), liq = cond * liquidShare(T, b.sw || 20, P);
  const r = model === 'game' ? gameTemp(b, partials(gases, P)) : realTemp(b, gases, P, prm, { T, liquid: liq, solid: cond - liq });
  return Object.assign(r, { vapour: m, P, dry });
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

module.exports = { SIGMA, S0, ATM, KELVIN, MOLAR, curve, partials, teq, gameTemp, gameTau, realTemp, realTau, isGiant, condense, albedoModel, refAlbedo, liquidShare, molFractions, psatGame, vapourFor, withVapour, equilibria, settle, DEFAULT };
