// Runs the harness: node run.js [params.json]
// 1 gases in a new game vs real life, 2 game model reproduces saved temps, 3 Realistic model on real air,
// 4 Realistic model on the new game's air (with water vapour settling), 5 stability tests, 6 long-running save.
'use strict';
const fs = require('fs'), path = require('path');
const M = require('./model.js');
const BODIES = require('./bodies.js');
const fitted = path.join(__dirname, 'fitted.json');
const prm = JSON.parse(JSON.stringify(M.DEFAULT));
{ const fz = process.argv[2] || (fs.existsSync(fitted) ? fitted : null); if (fz) { const o = JSON.parse(fs.readFileSync(fz, 'utf8')); prm.gas = o.gas; prm.pairs = o.pairs; } }
const load = f => { const p = path.join(__dirname, 'data', f); return fs.existsSync(p) ? JSON.parse(fs.readFileSync(p, 'utf8')) : []; };
const ros = load('ros2021.json'), ros0 = load('ros2020.json'), nasa = load(fs.existsSync(path.join(__dirname, 'data', 'nasa2201.json')) ? 'nasa2201.json' : 'nasa2199.json');
const C = T => (T - M.KELVIN).toFixed(0).padStart(5) + ' C';
const pad = (s, n) => String(s).padEnd(n);
const molFrac = (gases) => { const tot = Object.entries(gases).reduce((a, [n, m]) => a + m / (M.MOLAR[n] || 30), 0); const o = {}; for (const [n, m] of Object.entries(gases)) o[n] = (m / (M.MOLAR[n] || 30)) / tot; return o; };
const fmtX = (x) => Object.entries(x).filter(([, v]) => v > 0.0005).sort((a, b) => b[1] - a[1]).map(([k, v]) => k.replace('noblegas', 'Ar').replace('nitrogen', 'N2').replace('oxygen', 'O2').replace('hydrogen', 'H2').replace('hel3', 'He').replace('water', 'H2O').replace('fuel', 'CH4').replace('co2', 'CO2') + ' ' + (v * 100).toFixed(v < 0.01 ? 2 : 1) + '%').join(', ');
function gameBody(save, bd) {
  const s = save.find(x => x.id === bd.id); if (!s) return null;
  const S = M.S0 / (bd.a * bd.a) * (1 + (s.mir || 0)) * (1 - (s.sh || 0));
  const gases = Object.assign({}, s.gas); delete gases.volatile; delete gases.metal;
  const tot = Object.values(gases).reduce((a, b) => a + b, 0);
  const waterAvail = ((s.water || {}).s0 || 0) + ((s.water || {}).s1 || 0) + ((s.water || {}).s2 || 0); // not underground
  return { s, b: { name: bd.name, S, albedo: s.alb, g: s.g, internalFlux: s.int, R: bd.R, sw: s.sw }, gases, P: s.P, ideal: tot > 0 && s.P > 0 ? tot / s.P : null, waterAvail };
}
const out = [];
const log = (...a) => out.push(a.join(' '));

// 1. gases
log('## 1. New game (Roscosmos 2021-01-04) vs real life: air');
log(pad('Body', 10), pad('Game P (atm)', 13), pad('Real P (atm)', 13), pad('Game air (mol %)', 46), 'Real air');
for (const bd of BODIES) {
  const g = gameBody(ros, bd); if (!g) continue;
  const ra = bd.realAir;
  if (!ra && !(g.P > 0) && !bd.giant) continue;
  log(pad(bd.name, 10), pad(g.P > 1e4 ? g.P.toExponential(1) : g.P.toPrecision(3), 13), pad(ra ? ra.P.toPrecision(3) : (bd.giant ? '(no surface)' : '0'), 13), pad(fmtX(molFrac(g.gases)), 46), ra ? fmtX(ra.x) : '');
}

// 2. game model reproduces the save
log('\n## 2. Game model check (saved vs recomputed, Roscosmos 2021-01-04)');
for (const bd of BODIES) {
  const g = gameBody(ros, bd); if (!g) continue;
  const r = M.gameTemp(g.b, M.partials(g.gases, g.P));
  log(pad(bd.name, 10), 'saved', C(g.s.T + M.KELVIN), ' recomputed', C(r.T), ' tau', r.tau.toPrecision(3));
}

// 3. Realistic model, real air
log('\n## 3. Realistic model on REAL air (game albedo, gravity, sunlight)');
log(pad('Body', 10), pad('Real', 8), pad('Realistic', 10), pad('Game model', 11), 'tau parts (Realistic)');
const score = [];
for (const bd of BODIES) {
  const g = gameBody(ros, bd); if (!g) continue;
  let real, gameM, note = '';
  if (bd.giant) { real = M.realTemp(g.b, g.gases, g.P, prm); gameM = M.gameTemp(g.b, M.partials(g.gases, g.P)); }
  else if (bd.realAir) {
    const dry = {}; for (const [n, x] of Object.entries(bd.realAir.x)) dry[n] = x * (M.MOLAR[n] || 30);
    const k = bd.realAir.P / Object.values(dry).reduce((a, b) => a + b, 0); for (const n in dry) dry[n] *= k;
    if (bd.water) {
      const ref = prm.refs[bd.name], W = ref ? ref.liquid + ref.solid : 0;
      const st = M.settle('real', g.b, dry, 1, W, bd.realT, prm); real = st;
      const eq = M.equilibria('real', g.b, dry, 1, W, prm).filter(e => e.stable).map(e => C(e.T).trim()).join(' / ');
      const eqG = M.equilibria('game', g.b, dry, 1, W, prm).filter(e => e.stable).map(e => C(e.T).trim()).join(' / ');
      gameM = M.settle('game', g.b, dry, 1, W, bd.realT, prm);
      note = ' stable: Realistic ' + eq + ' | Game ' + eqG;
    } else { const ref = prm.refs[bd.name] || {}; real = M.realTemp(g.b, dry, bd.realAir.P, prm, { T: bd.realT, liquid: ref.liquid || 0, solid: ref.solid || 0 }); gameM = M.gameTemp(g.b, M.partials(dry, bd.realAir.P)); }
  } else { real = M.realTemp(g.b, {}, 0, prm); gameM = M.gameTemp(g.b, {}); }
  score.push({ name: bd.name, err: real.T - bd.realT, atm: !!(bd.realAir || bd.giant) });
  log(pad(bd.name, 10), pad(C(bd.realT), 8), pad(C(real.T), 10), pad(C(gameM.T), 11), 'A ' + (real.A !== undefined ? real.A.toFixed(2) : g.b.albedo) + ' | ' + Object.entries(real.parts || {}).filter(([, v]) => v > 0.001).map(([k, v]) => k + ' ' + v.toPrecision(2)).join(', ') + note);
}

// 4. Realistic on the new game's own air, water settling
function settleSave(save, title) {
  log('\n## ' + title);
  log(pad('Body', 10), pad('Real', 8), pad('Saved', 8), pad('Realistic', 10), pad('vapour kPa', 11), pad('stable points', 18), 'albedo and surface');
  for (const bd of BODIES) {
    const g = gameBody(save, bd); if (!g) continue;
    if (!(g.P > 0) && !bd.giant) continue;
    let r, eqs = '';
    if (g.ideal && !M.isGiant(g.gases, g.P, prm, bd.name)) {
      const dry = Object.assign({}, g.gases); const waterNow = dry.water || 0; delete dry.water;
      r = M.settle('real', g.b, dry, g.ideal, g.waterAvail, g.s.T + M.KELVIN, prm);
      eqs = M.equilibria('real', g.b, dry, g.ideal, g.waterAvail, prm).filter(e => e.stable).map(e => C(e.T).trim()).join(' / ');
      r.pw = (M.partials(Object.assign({}, dry, { water: r.vapour }), r.P).water || 0) / 1000;
    } else { r = M.realTemp(g.b, g.gases, g.P, prm); r.pw = ((M.partials(g.gases, g.P).water) || 0) / 1000; }
    const al = r.al || {};
    log(pad(bd.name, 10), pad(C(bd.realT), 8), pad(C(g.s.T + M.KELVIN), 8), pad(C(r.T), 10), pad(r.pw ? r.pw.toPrecision(2) : '-', 11), pad(eqs, 18), 'A', (r.A !== undefined ? r.A : g.b.albedo).toFixed(2) + ' (game ' + g.b.albedo + ')', al.c !== undefined ? 'clouds ' + (al.c * 100).toFixed(0) + '% ice ' + (al.fi * 100).toFixed(0) + '% ocean ' + (al.fo * 100).toFixed(0) + '%' + (al.haze > 0.01 ? ' haze ' + al.haze.toFixed(2) : '') + (al.Rs > 0.01 ? ' sulfuric deck R ' + al.Rs.toFixed(2) : '') : '', r.P ? 'P ' + r.P.toPrecision(3) : '');
  }
}
settleSave(ros, '4. Realistic model on the NEW GAME air (Roscosmos 2021-01-04), water vapour allowed to settle');

// 5. stability tests on Earth (real air, the game's water: 14.6 Mt ocean, 0.46 Mt ice)
const EW = 14.64e6 + 0.4635e6;
log('\n## 5. Earth tests (Realistic | Game), water vapour settles');
{
  const bd = BODIES.find(x => x.name === 'EARTH'), g = gameBody(ros, bd);
  const mk = (co2) => { const x = Object.assign({}, bd.realAir.x, { co2 }); const dry = {}; for (const [n, v] of Object.entries(x)) dry[n] = v * (M.MOLAR[n] || 30); const k = 1 / Object.values(dry).reduce((a, b) => a + b, 0); for (const n in dry) dry[n] *= k; return dry; };
  const run = (label, co2, sMul) => {
    const b = Object.assign({}, g.b, { S: g.b.S * sMul });
    const r = M.settle('real', b, mk(co2), 1, EW, 288, prm), q = M.settle('game', b, mk(co2), 1, EW, 288, prm);
    log(pad(label, 34), C(r.T), '|', C(q.T));
    return r.T;
  };
  const t0 = run('today (415 ppm)', 415e-6, 1);
  const t1 = run('CO2 doubled (830 ppm)', 830e-6, 1);
  run('CO2 x4 (1660 ppm)', 1660e-6, 1);
  run('CO2 1% (10000 ppm)', 0.01, 1);
  run('pre-industrial (280 ppm)', 280e-6, 1);
  run('sunlight +10%', 415e-6, 1.10);
  run('sunlight +25%', 415e-6, 1.25);
  run('sunlight -10%', 415e-6, 0.90);
  run('sunlight -15%', 415e-6, 0.85);
  run('sunlight -20%', 415e-6, 0.80);
  { const b = Object.assign({}, g.b, { S: g.b.S }); const r = M.settle('real', b, mk(415e-6), 1, EW, 230, prm); log(pad('today, starting frozen (-43 C)', 34), C(r.T), '(snowball stays?)'); }
  log('CO2-doubling warming (Realistic):', (t1 - t0).toFixed(2), 'K (real-world estimate 2-4.5 K)');
  const eqR = M.equilibria('real', g.b, mk(415e-6), 1, EW, prm), eqG = M.equilibria('game', g.b, mk(415e-6), 1, EW, prm);
  log('fixed points Realistic:', eqR.map(e => C(e.T).trim() + (e.stable ? ' stable' : ' unstable')).join(', '));
  log('fixed points Game:     ', eqG.map(e => C(e.T).trim() + (e.stable ? ' stable' : ' unstable')).join(', '));
}

// 6. long-running save
settleSave(nasa, "6. a long-running NASA save under Realistic (where each body would settle)");
require('./tests.js')(M, prm, BODIES, { ros, nasa, gameBody, log, C, pad });

// score
const atm = score.filter(s => s.atm), rms = Math.sqrt(atm.reduce((a, s) => a + s.err * s.err, 0) / atm.length);
log('\nRMS error, bodies with air:', rms.toFixed(1), 'K  (' + atm.map(s => s.name + ' ' + (s.err >= 0 ? '+' : '') + s.err.toFixed(0)).join(', ') + ')');
console.log(out.join('\n'));
module.exports = { rms };
