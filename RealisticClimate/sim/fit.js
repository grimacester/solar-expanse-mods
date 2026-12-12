// Fits the Realistic greenhouse numbers to real planets: node sim\fit.js  (writes sim\fitted.json)
'use strict';
const fs = require('fs'), path = require('path');
const M = require('./model.js'), BODIES = require('./bodies.js');
const ros = JSON.parse(fs.readFileSync(path.join(__dirname, 'data', 'ros2021.json'), 'utf8'));
const body = (name) => { const bd = BODIES.find(b => b.name === name), s = ros.find(x => x.id === bd.id);
  return { name, S: M.S0 / (bd.a * bd.a), albedo: s.alb, g: s.g, internalFlux: s.int, R: bd.R, sw: s.sw }; };
const dryOf = (x, P) => { const d = {}; for (const [n, v] of Object.entries(x)) d[n] = v * (M.MOLAR[n] || 30); const k = P / Object.values(d).reduce((a, b) => a + b, 0); for (const n in d) d[n] *= k; return d; };
const E = body('EARTH'), V = body('VENUS'), Ma = body('MARS'), Ti = body('TITAN');
const EW = 14.64e6 + 0.4635e6;
function earth(prm, co2, sMul) {
  const x = Object.assign({}, prm.refs.EARTH.x, { co2: co2 || 415e-6 });
  const b = Object.assign({}, E, { S: E.S * (sMul || 1) });
  return M.settle('real', b, dryOf(x, 1), 1, EW, 288, prm);
}
function fixed(b, ref, prm, mod) { const x = Object.assign({}, ref.x, mod || {}); return M.realTemp(b, dryOf(x, ref.P * (mod && mod._P || 1)), ref.P * (mod && mod._P || 1), prm, { T: ref.T, liquid: ref.liquid, solid: ref.solid }); }
function evaluate(prm) {
  const e0 = earth(prm), e2 = earth(prm, 830e-6);
  const v = fixed(V, prm.refs.VENUS, prm), m = M.settle('real', Ma, dryOf(prm.refs.MARS.x, prm.refs.MARS.P), 1, 69130, 210, prm);
  const t = fixed(Ti, prm.refs.TITAN, prm);
  const tN = fixed(Ti, prm.refs.TITAN, prm, { fuel: 0, hydrogen: 0 });
  const tg = M.settle('real', Ti, { nitrogen: 15.03e6, fuel: 2.853e6 }, 17.093e6 / 1.415, 8.58e6, 94, prm); // new-game inventory, methane rains out
  const tw = M.settle('real', Ti, { nitrogen: 15.03e6, fuel: 2.853e6 }, 17.093e6 / 1.415, 8.58e6, 118, prm); // same, starting with all methane in the air
  return { earth: e0.T, ecs: e2.T - e0.T, venus: v.T, mars: m.T, titan: t.T, titanN2: tN.T, titanGame: tg.T, titanGameWarm: tw.T };
}
const target = { earth: [288, 1], ecs: [3.0, 3], venus: [737, 0.1], mars: [210, 0.5], titan: [94, 1], titanN2: [85, 0.3], titanGame: [95, 1], titanGameWarm: [95, 1] };
const cost = r => Object.entries(target).reduce((a, [k, [v, w]]) => a + Math.pow((r[k] - v) * w, 2), 0);
const knobs = [
  ['gas.water.A', 0.20], ['gas.co2.A', 0.052], ['gas.co2.B', 1.4e-6], ['pairs.nitrogen+nitrogen', 1e-6], ['pairs.fuel+nitrogen', 9.5e-5], ['gas.water.U', 6.16],
];
const get = (o, p) => { const k = p.split('.'); let x = o; for (let i = 0; i < k.length - 1; i++) x = x[k[i]]; return [x, k[k.length - 1]]; };
let prm = JSON.parse(JSON.stringify(M.DEFAULT));
if (fs.existsSync(path.join(__dirname, 'fitted.json'))) { const fz = JSON.parse(fs.readFileSync(path.join(__dirname, 'fitted.json'), 'utf8')); prm.gas = fz.gas; prm.pairs = fz.pairs; }
let best = evaluate(prm), bc = cost(best);
console.log('start', JSON.stringify(best), bc.toFixed(3));
let step = 0.2;
for (let round = 0; round < (+process.argv[2] || 12); round++) {
  let improved = false;
  for (const [p] of knobs) {
    for (const f of [1 + step, 1 / (1 + step)]) {
      const trial = JSON.parse(JSON.stringify(prm)); const [o, k] = get(trial, p); o[k] *= f;
      const r = evaluate(trial), c = cost(r);
      if (c < bc) { prm = trial; best = r; bc = c; improved = true; break; }
    }
  }
  if (!improved) step /= 2;
  console.log('round', round, 'step', step.toFixed(4), JSON.stringify(Object.fromEntries(Object.entries(best).map(([k, v]) => [k, +v.toFixed(2)]))), bc.toFixed(3));
  if (step < 0.002) break;
}
fs.writeFileSync(path.join(__dirname, 'fitted.json'), JSON.stringify({ gas: prm.gas, pairs: prm.pairs }, null, 1));
console.log(JSON.stringify({ water: prm.gas.water, co2: prm.gas.co2, pairs: prm.pairs }));
