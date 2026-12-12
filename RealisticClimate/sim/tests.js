// Extra harness sections: feedbacks, Titan, terraforming options on Frank's NASA save.
'use strict';
module.exports = function (M, prm, BODIES, h) {
  const { ros, nasa, gameBody, log, C, pad } = h;
  const clone = o => JSON.parse(JSON.stringify(o));
  const dryOf = (x, P) => { const d = {}; for (const [n, v] of Object.entries(x)) d[n] = v * (M.MOLAR[n] || 30); const k = P / Object.values(d).reduce((a, b) => a + b, 0); for (const n in d) d[n] *= k; return d; };
  const body = (save, name) => gameBody(save, BODIES.find(b => b.name === name));
  const EW = 14.64e6 + 0.4635e6;

  log('\n## 7. Earth feedbacks (CO2 415 -> 830 ppm)');
  {
    const E = body(ros, 'EARTH'), x = prm.refs.EARTH.x;
    const ecs = (p) => M.settle('real', E.b, dryOf(Object.assign({}, x, { co2: 830e-6 }), 1), 1, EW, 288, p).T - M.settle('real', E.b, dryOf(x, 1), 1, EW, 288, p).T;
    const full = ecs(prm), fixA = ecs(Object.assign(clone(prm), { fixAlbedo: true }));
    const noCl = clone(prm); noCl.clouds.tauLW = 0; noCl.clouds.R = 0;
    log('warming per CO2 doubling: full', full.toFixed(2), 'K | albedo held fixed', fixA.toFixed(2), 'K (real-world: 3 K, likely 2.5-4 K)');
    const r = M.settle('real', E.b, dryOf(x, 1), 1, EW, 288, prm);
    log('Earth today: albedo', r.A.toFixed(3), '| clouds', (r.al.c * 100).toFixed(0) + '%, ice', (r.al.fi * 100).toFixed(1) + '%, ocean', (r.al.fo * 100).toFixed(0) + '%, cloud infrared tau', r.al.tauCloudLW.toFixed(2));
  }

  log('\n## 8. Titan (real air 1.45 atm, 4.9% CH4; T fixed composition)');
  {
    const Ti = body(ros, 'TITAN'), ref = prm.refs.TITAN;
    const run = (label, x, p, Pm) => { const P = ref.P * (Pm || 1); const r = M.realTemp(Ti.b, dryOf(x, P), P, p || prm, { T: 94, liquid: 0, solid: ref.solid });
      log(pad(label, 44), C(r.T), '| A', r.A.toFixed(2), 'haze share', r.al.gamma.toFixed(2), '| tau', r.tau.toFixed(2), '(' + Object.entries(r.parts).filter(([, v]) => v > 0.005).map(([k, v]) => k + ' ' + v.toFixed(2)).join(', ') + ')'); return r; };
    run('real Titan', ref.x);
    const nh = clone(prm); nh.haze.absorb = 0; nh.haze.reflect = 0;
    run('haze removed (methane kept)', ref.x, nh);
    run('no methane (so no haze, no H2)', { nitrogen: 1 });
    run('methane x2 (9.8%)', { nitrogen: 0.90, fuel: 0.098, hydrogen: 0.001 });
    // new game inventory: N2 15.03 Mt, methane 2.853 Mt, water 8.58 Mt ice; ideal from the Solex save (P 1.415 at 17.093 Mt)
    const ideal = 17.093e6 / 1.415, dry = { nitrogen: 15.03e6, fuel: 2.853e6 };
    const st = M.settle('real', Ti.b, dry, ideal, 8.58e6, 94, prm);
    const eq = M.equilibria('real', Ti.b, dry, ideal, 8.58e6, prm, 60, 200).map(e => C(e.T).trim() + (e.stable ? ' stable' : ' unstable')).join(', ');
    log('new-game Titan fixed points:', eq);
    log(pad('new game inventory, methane rains out', 44), C(st.T), '| P', st.P.toFixed(3), 'atm, CH4 in air', (st.dry.fuel / 1e6).toFixed(2), 'of 2.85 Mt, A', st.A.toFixed(2));
  }

  if (!nasa.length) return;
  log('\n## 9. Terraforming options on the NASA save (Realistic, settled)');
  const opt = (name, label, f) => {
    const g = body(nasa, name); const o = f(g) || {};
    const b = Object.assign({}, g.b, { S: M.S0 / Math.pow(BODIES.find(x => x.name === name).a, 2) * (1 + (o.mir !== undefined ? o.mir : (g.s.mir || 0))) * (1 - (o.sh !== undefined ? o.sh : (g.s.sh || 0))) });
    const dry = Object.assign({}, g.gases); delete dry.water;
    for (const [k, v] of Object.entries(o.mult || {})) dry[k] = (dry[k] || 0) * v;
    for (const [k, v] of Object.entries(o.add || {})) dry[k] = (dry[k] || 0) + v;
    const r = M.settle('real', b, dry, g.ideal, g.waterAvail + (o.water || 0), g.s.T + M.KELVIN, prm);
    log(pad(name + ': ' + label, 52), C(r.T), '| P', r.P.toFixed(2), 'atm | A', r.A.toFixed(2), '| clouds', (r.al.c * 100).toFixed(0) + '%', 'ice', (r.al.fi * 100).toFixed(0) + '%', r.al.Rs > 0.01 ? 'sulfuric R ' + r.al.Rs.toFixed(2) : '', r.al.haze > 0.01 ? 'haze ' + r.al.haze.toFixed(2) : '', r.dry.fuel !== undefined ? 'CH4 gas ' + (r.dry.fuel / 1e6).toFixed(2) + ' Mt' : '');
  };
  const V = body(nasa, 'VENUS');
  log('(Venus now: shades ' + ((V.s.sh || 0) * 100).toFixed(1) + '%, ' + V.P.toFixed(2) + ' atm)');
  for (const sh of [0, null, 0.15, 0.3, 0.5]) for (const m of [0.5, 1, 2]) opt('VENUS', 'shades ' + (sh === null ? 'as now' : (sh * 100) + '%') + ', CO2 x' + m, () => ({ sh: sh === null ? undefined : sh, mult: { co2: m } }));
  for (const mir of [0, 0.3, 0.5, 0.7, 1.0]) opt('MARS', 'mirrors +' + (mir * 100) + '%', () => ({ mir }));
  opt('MARS', 'mirrors +50%, CO2 x2', () => ({ mir: 0.5, mult: { co2: 2 } }));
  for (const mir of [0, 20, 40, 60, 80]) opt('TITAN', 'mirrors +' + (mir * 100) + '%', () => ({ mir }));
  opt('TITAN', 'mirrors +4000%, +5 Mt CO2', () => ({ mir: 40, add: { co2: 5e6 } }));
  opt('TITAN', 'no mirrors, methane removed', () => ({ mult: { fuel: 0 } }));
  opt('TITAN', 'no mirrors, +5 Mt CO2', () => ({ add: { co2: 5e6 } }));
};
