// Translations of the mods: collects texts, writes and checks <Mod>/lang/<language>.po. Needs only node.
//   node lang-tool.js check [Mod ...]          every text translated in every language, {0} marks and tags the same, nothing left over (exit 1 if not)
//   node lang-tool.js list <Mod> [all]         numbered English texts that miss a translation (all = every text)
//   node lang-tool.js write <Mod> <file>       takes over translations; the file holds "@de-DE" lines, then "number|text" lines as numbered by "list <Mod> all"
// Texts are the quoted first arguments of Lang.T / Lang.F / Lang.N in <Mod>/*.cs, lines "// lang: text" (texts that reach Lang.T through a variable),
// the names and descriptions in the mod's Teddit data, and the entries with a key in <Mod>/lang/en-US.po (changed words of the game).
const fs = require('fs'), path = require('path'), R = __dirname;
const LANGS = ['de-DE', 'fr-FR', 'es-ES', 'it-IT', 'pt-BR', 'pt-PT', 'pl-PL', 'ru-RU', 'tr-TR', 'jp-JP', 'ko-KO', 'zh-CN'];
const TEDDIT = { HabitabilityRework: 'HabitabilityRework', MirrorReadout: 'SolarCannon', ImpactMaterials: 'AsteroidImpact', RealisticClimate: 'BoschReactor', MoonFreight: 'MoonFreight', SurfaceToOrbitRebalance: 'SurfaceToOrbitRebalance' };
const un = s => s.replace(/\\u([0-9a-fA-F]{4})|\\(.)/g, (m, u, c) => u ? String.fromCharCode(parseInt(u, 16)) : c === 'n' ? '\n' : c === 't' ? '\t' : c === 'r' ? '\r' : c);
const q = s => '"' + s.replace(/\\/g, '\\\\').replace(/"/g, '\\"').replace(/\n/g, '\\n').replace(/\t/g, '\\t') + '"';
const read = f => fs.readFileSync(f, 'utf8').replace(/^\ufeff/, '');
const id = e => (e.ctx ? e.ctx + '\u0004' : '') + e.en;

function parse(po) {
  const out = []; let e = {}, p = null;
  const done = () => { if (e.en && e.str !== undefined) out.push(e); e = {}; p = null; };
  for (const raw of po.split('\n')) {
    const l = raw.trim(), m = /^(msgctxt|msgid|msgstr)?\s*"(.*)"$/.exec(l);
    if (!m) { if (p === 'str') done(); continue; }
    if (m[1]) { const k = { msgctxt: 'ctx', msgid: 'en', msgstr: 'str' }[m[1]]; if (p === 'str') done(); p = k; e[k] = un(m[2]); } else if (p) e[p] += un(m[2]);
  }
  done(); return out;
}
function teddit(mod) {
  const d = TEDDIT[mod] && path.join(R, 'TedditMods', TEDDIT[mod]), out = [];
  if (!d) return out;
  for (const f of ['facilities', 'research', 'contracts', 'resources', 'spacecraft', 'launch_vehicles']) {
    const file = path.join(d, f + '.yaml'); if (!fs.existsSync(file)) continue;
    let top = null;
    for (const l of read(file).split(/\r?\n/)) {
      let m = /^([A-Za-z0-9_]+):\s*$/.exec(l); if (m) { top = m[1]; continue; }
      m = /^  (name|title|description|descriptionEnd|capabilities):\s*(.+?)\s*$/.exec(l); if (!m || !top) continue;
      if (!/^".*"$/.test(m[2])) throw new Error(file + ': text not in double quotes: ' + l);
      const s = f === 'research' || f === 'contracts';
      const key = { name: s ? top + '_Title' : top, title: top + '_Title', descriptionEnd: top + '_fluffEnd',
        description: f === 'research' ? top + '_Description ' + top + '_fluff' : f === 'contracts' ? top + '_fluff' : top + '_Description' }[m[1]];
      if (!key) throw new Error(file + ': ' + m[1] + ' is not handled yet');
      out.push({ ctx: key, en: un(m[2].slice(1, -1)), at: f + '.yaml' });
    }
  }
  return out;
}
function collect(mod) {
  const out = [], seen = new Set(), add = e => { if (!seen.has(id(e))) { seen.add(id(e)); out.push(e); } };
  for (const f of fs.readdirSync(path.join(R, mod)).filter(x => x.endsWith('.cs')).sort()) {
    const t = read(path.join(R, mod, f));
    const re = /\bLang\.([TFN])\(\s*(?:(\$|@)?"((?:[^"\\]|\\.)*)"(\s*\+)?|([^)"][^\n]{0,80}))|^[ \t]*\/\/ lang: (.+)$/gm; let m;
    while (m = re.exec(t)) {
      const at = f + ':' + t.slice(0, m.index).split('\n').length;
      if (m[6]) { add({ en: un(m[6].trim()), at }); continue; }
      if (m[5] !== undefined) { const lit = m[5].match(/"((?:[^"\\]|\\.)*)"/g); if (/\?/.test(m[5]) && lit) console.log(`  note ${mod}/${at}: choose between two Lang.T calls, not inside one`); continue; }
      if (m[2] || m[4]) throw new Error(`${mod}/${at}: the first argument must be one plain "text"`);
      add({ en: un(m[3]), at });
    }
  }
  teddit(mod).forEach(add);
  const en = path.join(R, mod, 'lang', 'en-US.po');
  if (fs.existsSync(en)) for (const e of parse(read(en))) if (e.ctx) add({ ctx: e.ctx, en: e.str, at: 'en-US.po' });
  return out;
}
const have = (mod, l) => { const f = path.join(R, mod, 'lang', l + '.po'), o = {}; if (fs.existsSync(f)) for (const e of parse(read(f))) if (e.str) o[id(e)] = e.str; return o; };
const marks = s => (s.match(/\{\d+[^}]*\}|<[^>]+>/g) || []).sort().join(' ');
const mods = () => fs.readdirSync(R).filter(m => fs.existsSync(path.join(R, m, m + '.cs')) && fs.existsSync(path.join(R, m, 'lang')));

const [cmd, ...a] = process.argv.slice(2);
if (cmd === 'list') {
  const t = collect(a[0]), h = LANGS.map(l => have(a[0], l));
  t.forEach((e, i) => { if (a[1] === 'all' || h.some(x => !x[id(e)])) console.log(`${i + 1}|${e.en.replace(/\n/g, '\\n')}${e.ctx ? '   [' + e.ctx + ']' : ''}`); });
} else if (cmd === 'write') {
  const t = collect(a[0]), add = {}; let l = null;
  for (const line of read(a[1]).split(/\r?\n/)) {
    if (!line.trim()) continue;
    if (line[0] === '@') { l = line.slice(1).trim(); if (!LANGS.includes(l)) throw new Error('unknown language ' + l); add[l] = {}; continue; }
    const m = /^(\d+)\|(.*)$/.exec(line); if (!m || !t[m[1] - 1]) throw new Error('bad line: ' + line);
    add[l][id(t[m[1] - 1])] = m[2].replace(/\\n/g, '\n');
  }
  const d = path.join(R, a[0], 'lang'); fs.mkdirSync(d, { recursive: true });
  for (const l of LANGS) {
    const h = Object.assign(have(a[0], l), add[l]);
    const s = `# ${a[0]}, a Solar Expanse mod by grimacester. Language: ${l}. How to correct a text: lang/README.md\nmsgid ""\nmsgstr "Content-Type: text/plain; charset=UTF-8\\n"\n\n` +
      t.filter(e => h[id(e)]).map(e => `#: ${e.at.replace(/:\d+$/, '')}\n${e.ctx ? 'msgctxt ' + q(e.ctx) + '\n' : ''}msgid ${q(e.en)}\nmsgstr ${q(h[id(e)])}\n`).join('\n');
    fs.writeFileSync(path.join(d, l + '.po'), s);
  }
} else if (cmd === 'check') {
  let bad = 0; const say = s => { bad++; console.log(s); };
  for (const mod of a.length ? a : mods()) {
    const t = collect(mod), ids = new Set(t.map(id));
    for (const l of LANGS) {
      const h = have(mod, l);
      for (const e of t) { const s = h[id(e)]; if (!s) say(`${mod} ${l}: missing: ${e.en.slice(0, 80)}`); else if (marks(s) !== marks(e.en)) say(`${mod} ${l}: marks differ: ${e.en.slice(0, 60)} -> ${s.slice(0, 60)}`); else if (/^\s/.test(s) !== /^\s/.test(e.en) || /\s$/.test(s) !== /\s$/.test(e.en)) say(`${mod} ${l}: space at start or end differs: ${e.en.slice(0, 60)}`); }
      for (const k in h) if (!ids.has(k)) say(`${mod} ${l}: no longer used: ${k.slice(0, 80)}`);
    }
    console.log(`${mod}: ${t.length} texts, ${LANGS.length} languages`);
  }
  console.log(bad ? bad + ' problem(s)' : 'all good'); process.exit(bad ? 1 : 0);
} else console.log(read(__filename).split('\n').slice(0, 8).join('\n'));
